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
        public static HashSet<int> ExteriorWallIndices = new HashSet<int>();  // 外墙索引
        public static List<DbElement> ExtractedTexts = new List<DbElement>();
        public static List<DbElement> ExtractedDoorGraphics = new List<DbElement>();
        public static List<DbElement> ExtractedWindowGraphics = new List<DbElement>();
        public static DbPt PtBase = new DbPt(0, 0);
        public static double UserSillHeight = 900.0;

        // 上层续建模式：隐藏轴网提取，复用已有轴网
        public static bool UpperFloorMode = false;

        private string expectedDrawingPath, importedDrawingPath;
        private double drawingCenterX, drawingCenterY;
        public void ConfigureInformationMode(string path)
        {
            expectedDrawingPath=System.IO.Path.GetFullPath(path);
            Title="建筑信息提取 · 仅返回待核建筑记录";
            btnOK.Content="返回建筑信息";
            txtSill.IsEnabled=false;
            txtSill.Text="";
        }
        public List<ArchitecturalItem> ExportInformation(DrawingSource source)
        {
            if(IfCanceled||!basePointConfirmed||importedDrawingPath==null)throw new InvalidOperationException("图纸提取尚未完成。");
            source.BaseX=PtBase.X+drawingCenterX;source.BaseY=PtBase.Y+drawingCenterY;
            source.SelectionIds=string.Join(";",floorElementIds.OrderBy(x=>x,StringComparer.Ordinal));
            var revision=ArchitecturalWorkflow.SourceRevision(source);
            var output=new List<ArchitecturalItem>();
            Func<DbPt,DbPt,string> coords=(a,b)=>string.Join(",",new[]{a.X-PtBase.X,a.Y-PtBase.Y,b.X-PtBase.X,b.Y-PtBase.Y}.Select(n=>n.ToString("R",System.Globalization.CultureInfo.InvariantCulture)));
            foreach(var axis in ConvertedAxisLines)
                if(axis.ConPts!=null&&axis.ConPts.Count>=2)
                    output.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=revision,Kind="轴网",Coordinates=coords(axis.ConPts[0],axis.ConPts[1]),Evidence="来源：本层选中图元；算法提取轴线，轴号及尺寸待核"});
            foreach(var wall in ConvertedWallLines)
                output.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=revision,Kind="墙体",Coordinates=coords(wall.PtSt,wall.PtEnd),Evidence="来源：本层选中墙线；自动中心线/手动线须核对。墙厚、承重角色未指定"});
            var raw=DwgAutoClassifier.ExtractAllLines(FloorElements.ToList());
            var openings=DwgAutoClassifier.DetectOpenings(FloorElements.ToList(),raw,ConvertedWallLines,0,0);
            foreach(var o in openings)
            {
                if(o.NearestWall==null||o.OnWallPoint==null)continue;
                var dir=DwgAutoClassifier.NormalizedDir(o.NearestWall);
                var a=new DbPt(o.OnWallPoint.X-dir.X*o.Width/2,o.OnWallPoint.Y-dir.Y*o.Width/2);
                var b=new DbPt(o.OnWallPoint.X+dir.X*o.Width/2,o.OnWallPoint.Y+dir.Y*o.Width/2);
                output.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=revision,Kind="门窗洞口",Coordinates=coords(a,b),Label=o.MarkText,
                    Height=o.Height>0?(double?)o.Height:null,Evidence="来源文字图元："+(o.TextElement?.UniqueId??"未知")+"；按编号与附近墙线推测，须核对门窗表及父墙；窗台未赋默认值"});
            }
            return output;
        }

        private UserInterface ui;
        private Document doc;
        private GuiDB.View gView;
        private View2D view2D;
        private List<DbElement> elesTemp = new List<DbElement>();
        private List<DbElement> initElemets = new List<DbElement>();
        private bool ifOpen = false, commandRunning = false;
        private HashSet<string> floorElementIds;
        private bool basePointConfirmed;
        private IEnumerable<DbElement> FloorElements =>
            initElemets.Where(e => floorElementIds != null && floorElementIds.Contains(e.UniqueId.ToString()));

        private bool RequireFloorSelection()
        {
            if (floorElementIds != null && floorElementIds.Count > 0) return true;
            ui.WriteCmdLine("请先框选本层图元，避免混入其他楼层、立面和详图。", null, null, true);
            return false;
        }

        private void btnFloorScope_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning) return;
            commandRunning = true;
            gView.EleUsers.AddRange(gView.EleLocks);
            gView.EleLocks.Clear();
            ui.RunInChildThread(obj =>
            {
                try
                {
                    var picked = ui.BoxSelect("框选当前楼层完整平面图元（含轴网、墙线、门窗及编号），右键确认", out string _, null);
                    if (picked == null || picked.Count == 0) return;
                    var available = new HashSet<string>(initElemets.Select(x => x.UniqueId.ToString()));
                    var selected = new HashSet<string>(picked.Select(x => x.UniqueId.ToString()).Where(available.Contains));
                    if (selected.Count == 0) return;
                    ui.RunInMainThread(() =>
                    {
                        floorElementIds = selected;
                        axisPenId.Clear(); axisEleList.Clear();
                        wallLayerIds.Clear(); highlightedWalls.Clear();
                        doorGfxIds.Clear(); winGfxIds.Clear(); textLayerIds.Clear(); highlightedOpenings.Clear();
                        ConvertedAxisLines.Clear(); ConvertedWallLines.Clear(); ExteriorWallIndices.Clear();
                        ExtractedTexts.Clear(); ExtractedDoorGraphics.Clear(); ExtractedWindowGraphics.Clear();
                        basePointConfirmed = false;
                        txtBasePt.Text = "基点：待指定";
                        foreach (var ele in initElemets) { ele.ColorIndex = -1; ele.WidthIndex = -1; }
                        foreach (var ele in FloorElements) { ele.ColorIndex = 4; ele.WidthIndex = 3; }
                        txtFloorScope.Text = $"本层已选 {selected.Count} 个图元";
                    });
                }
                catch (Exception ex) { ui.WriteCmdLine("本层选择失败：" + ex.Message, null, null, true); }
                finally
                {
                    ui.RunInMainThread(() =>
                    {
                        gView.EleLocks.AddRange(gView.EleUsers); gView.EleUsers.Clear();
                        commandRunning = false; ui.RedrawActiveView();
                    });
                }
            }, null, true);
        }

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
            OpenFileDialog dialog = new OpenFileDialog { Multiselect = false, Title = "请选择DWG文件", Filter = "(*.dwg)|*.dwg", FileName=expectedDrawingPath??"" };
            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            string strFile = System.IO.Path.GetFullPath(dialog.FileName);
            if(expectedDrawingPath!=null&&!string.Equals(strFile,expectedDrawingPath,StringComparison.OrdinalIgnoreCase))
            { ui.WriteCmdLine("请选择当前登记的原图："+expectedDrawingPath,null,null,true);return; }
            importedDrawingPath=strFile;
            txtDwgPath.Text = System.IO.Path.GetFileName(strFile);
            try
            {
                doc.AttachDwgRef(strFile);
                var dwgData = doc.GetDwgRefData();
                if (dwgData == null || dwgData.Count == 0) { doc.DetachDwgRef(strFile); return; }

                // 合并所有数据块（不止 .Last()，防止天正/多布局图纸数据分散）
                elesTemp.Clear();
                int blockIdx = 0;
                foreach (var block in dwgData)
                {
                    if (block?.Eles == null) continue;
                    elesTemp.AddRange(block.Eles);
                    blockIdx++;
                }

                // 诊断输出：列出每块的元素数量，帮助定位不同CAD格式的兼容性
                if (dwgData.Count > 1)
                {
                    var infoParts = new List<string>();
                    for (int i = 0; i < dwgData.Count; i++)
                    {
                        int cnt = dwgData[i]?.Eles?.Count ?? 0;
                        infoParts.Add($"块{i}({cnt}个)");
                    }
                    ui.WriteCmdLine($"DWG含{dwgData.Count}个数据块，合并共{elesTemp.Count}个图元: {string.Join(", ", infoParts)}", null, null, false);
                }
                else
                {
                    ui.WriteCmdLine($"DWG读取完成: {elesTemp.Count} 个图元。", null, null, false);
                }

                doc.DetachDwgRef(strFile);
                ifOpen = true;

                // 诊断：图元过少 → 可能是天正自定义对象无法解析
                if (elesTemp.Count < 20)
                {
                    ui.WriteCmdLine(
                        $"警告：仅读取到 {elesTemp.Count} 个图元，可能因图纸使用了天正/TSSD等专业软件的自定义对象，"
                        + "EasyBIM无法解析。请在天正中用【图形导出】→ 选择【天正3】格式重新保存DWG后再导入。",
                        null, null, true);
                }
            }
            catch { ui.WriteCmdLine("读取错误", null, null); return; }
            if (elesTemp.Count == 0) return;
            double dx_Min = elesTemp.Min(ele => ele.EleArea.MinX), dx_Max = elesTemp.Max(ele => ele.EleArea.MaxX);
            double dy_Min = elesTemp.Min(ele => ele.EleArea.MinY), dy_Max = elesTemp.Max(ele => ele.EleArea.MaxY);
            double dx = (dx_Max - dx_Min) / 2 + dx_Min, dy = (dy_Max - dy_Min) / 2 + dy_Min;
            drawingCenterX=dx;drawingCenterY=dy;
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
            if (commandRunning || !ifOpen || !RequireFloorSelection()) return; commandRunning = true;
            ui.RunInChildThread((obj) =>
            {
                DbPt pt = ui.PickPoint("指定底图基点", out string _);
                if (pt != null) { PtBase = new DbPt(pt.X, pt.Y); basePointConfirmed = true; ui.RunInMainThread(() => txtBasePt.Text = $"基点: ({pt.X:F0}, {pt.Y:F0})"); }
                commandRunning = false;
            }, null, false);
        }
        #endregion

        #region 智能识别
        private void btnSmartDetect_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning)
            {
                if (!ifOpen) ui.WriteCmdLine("请先打开 DWG 底图。", null, null, true);
                return;
            }
            if (!RequireFloorSelection()) return;
            commandRunning = true;

            try
            {
                // 1. 通用提取所有线段
                var allLines = DwgAutoClassifier.ExtractAllLines(FloorElements.ToList());
                if (allLines.Count == 0)
                {
                    ui.WriteCmdLine("底图中未检测到任何线段，请检查图纸内容。", null, null, true);
                    commandRunning = false;
                    return;
                }

                // 2. 计算图纸范围
                DwgAutoClassifier.ComputeExtent(allLines, out double minX, out double maxX, out double minY, out double maxY);
                double extentX = maxX - minX;
                double extentY = maxY - minY;

                // 3. 轴网自动分类
                var axisLines = DwgAutoClassifier.ClassifyAxes(allLines, extentX, extentY);
                ConvertedAxisLines.Clear();
                if (axisLines.Count > 0)
                {
                    var axes = DwgAutoClassifier.GenerateAxesFromLines(axisLines);
                    ConvertedAxisLines.AddRange(axes);
                    // 预览高亮：轴网线变红
                    HighlightDetectedAxesInPreview(axisLines);
                }

                // 4. 墙体自动分类
                var wallLines = DwgAutoClassifier.ExtractWallCenterlines(allLines, axisLines);
                ConvertedWallLines.Clear();
                ConvertedWallLines.AddRange(wallLines);

                // 预览高亮：墙线变蓝
                HighlightDetectedWallsInPreview(wallLines);

                // 5. 门窗识别（传原始线段用于图形精确定位）
                // 注：内外墙判断由 BuildingSkeletonCmd.GenerateWallPanels 的图论法负责
                var openings = DwgAutoClassifier.DetectOpenings(FloorElements.ToList(), allLines, wallLines, 0, 0);
                ExtractedTexts.Clear();
                ExtractedDoorGraphics.Clear();
                ExtractedWindowGraphics.Clear();
                UserSillHeight = 900.0;
                double.TryParse(txtSill.Text, out UserSillHeight);

                foreach (var op in openings)
                {
                    if (op.TextElement != null)

                        ExtractedTexts.Add(op.TextElement);
                }

                // 7. 统计并输出摘要
                int axisCount = ConvertedAxisLines.Count;
                int wallCount = ConvertedWallLines.Count;
                int openingCount = openings.Count;
                int doorCount = openings.Count(o => o.IsDoor);
                int winCount = openings.Count(o => !o.IsDoor);

                string summary = $"智能识别完成！轴网 {axisCount} 根，墙体 {wallCount} 段，"
                               + $"门窗 {openingCount} 樘（门 {doorCount} / 窗 {winCount}）";
                ui.WriteCmdLine(summary, null, null, false);

                if (axisCount == 0)
                    ui.WriteCmdLine("未检测到轴网，如需要请手动拾取。", null, null, true);
                if (wallCount == 0)
                    ui.WriteCmdLine("未检测到墙体，请检查图纸是否包含双线墙或单线墙。", null, null, true);
            }
            catch (Exception ex)
            {
                ui.WriteCmdLine($"智能识别异常: {ex.Message}", null, null, true);
            }
            finally
            {
                commandRunning = false;
            }
        }

        private void HighlightDetectedAxesInPreview(List<DbLine> axisLines)
        {
            // 遍历预览视图中的元素，将与轴网线重合的标记为红色
            foreach (DbElement ele in FloorElements)
            {
                foreach (var axLine in axisLines)
                {
                    if (ele.Lines != null && ele.Lines.Count > 0)
                    {
                        bool match = false;
                        foreach (DbLine dl in ele.Lines)
                        {
                            double dist = DwgAutoClassifier.PointToLineDist(
                                new DbPt((dl.PtSt.X + dl.PtEnd.X) / 2.0, (dl.PtSt.Y + dl.PtEnd.Y) / 2.0, 0),
                                axLine.PtSt, axLine.PtEnd);
                            double angDiff = Math.Abs(DwgAutoClassifier.LineAngle(dl) - DwgAutoClassifier.LineAngle(axLine));
                            if (angDiff > 180.0) angDiff = 360.0 - angDiff;
                            if (dist < 50.0 && (angDiff < 8.0 || Math.Abs(angDiff - 180.0) < 8.0))
                            { match = true; break; }
                        }
                        if (match)
                        {
                            ele.ColorIndex = 1;  // 红色 = 轴网
                            ele.WidthIndex = 3;
                            break;
                        }
                    }
                }
            }
            ui.RedrawActiveView();
        }

        private void HighlightDetectedWallsInPreview(List<DbLine> wallLines)
        {
            foreach (DbElement ele in FloorElements)
            {
                // 跳过已标记为轴网的元素
                if (ele.ColorIndex == 1) continue;

                foreach (var wLine in wallLines)
                {
                    if (ele.Lines != null && ele.Lines.Count > 0)
                    {
                        bool match = false;
                        foreach (DbLine dl in ele.Lines)
                        {
                            double dist = DwgAutoClassifier.PointToLineDist(
                                new DbPt((dl.PtSt.X + dl.PtEnd.X) / 2.0, (dl.PtSt.Y + dl.PtEnd.Y) / 2.0, 0),
                                wLine.PtSt, wLine.PtEnd);
                            double angDiff = Math.Abs(DwgAutoClassifier.LineAngle(dl) - DwgAutoClassifier.LineAngle(wLine));
                            if (angDiff > 180.0) angDiff = 360.0 - angDiff;
                            if (dist < 100.0 && (angDiff < 8.0 || Math.Abs(angDiff - 180.0) < 8.0))
                            { match = true; break; }
                        }
                        if (match)
                        {
                            ele.ColorIndex = 4;  // 蓝色 = 墙体
                            ele.WidthIndex = 3;
                            break;
                        }
                    }
                }
            }
            ui.RedrawActiveView();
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
            if (!ifOpen || commandRunning || !RequireFloorSelection()) return; commandRunning = true;
            gView.EleUsers.AddRange(gView.EleLocks); gView.EleLocks.Clear(); ui.RedrawActiveView();
            ui.RunInChildThread((obj) =>
            {
                string prompt = type == 1 ? "轴网线" : (type == 2 ? "墙线" : (type == 3 ? "门图形" : (type == 4 ? "窗图形" : "文字标注")));
                ApiElementFilter filter = (type == 1) ? new ApiElementFilter(new HashSet<Type> { typeof(Line), typeof(ElementBlock) }) : null;
                List<DbElement> picked = ui.BoxSelect($"拾取[{prompt}]图层 (右键确认)", out string _, filter);
                if (picked != null) picked = picked.Where(x => floorElementIds.Contains(x.UniqueId.ToString())).ToList();
                if (picked != null && picked.Count > 0)
                {
                    int penNum = picked[0].LayerId;
                    List<int> targetList = (type == 1) ? axisPenId : (type == 2) ? wallLayerIds : (type == 3) ? doorGfxIds : (type == 4) ? winGfxIds : textLayerIds;
                    int colorIdx = type == 1 ? 1 : (type == 2 ? 4 : (type == 3 ? 6 : (type == 4 ? 3 : 2)));
                    if (!targetList.Contains(penNum))
                    {
                        targetList.Add(penNum);
                        List<DbElement> hEles = new List<DbElement>();
                        foreach (DbElement ele in FloorElements)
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
            List<DbLine> rawLines = new List<DbLine>();
            foreach (DbElement ele in FloorElements)
            {
                if (!wallLayerIds.Contains(ele.LayerId)) continue;
                if (ele is ElementBlock block)
                    ExtractLinesFromBlock(block, rawLines);
                else if (ele.Lines.Count > 0)
                    foreach (DbLine dl in ele.Lines)
                        rawLines.Add(new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy()));
            }
            ConvertedWallLines.AddRange(rawLines);
        }
        private void ProcessOpenings()
        {
            double.TryParse(txtSill.Text, out UserSillHeight);
            ExtractedTexts.Clear(); ExtractedDoorGraphics.Clear(); ExtractedWindowGraphics.Clear();
            foreach (DbElement ele in FloorElements)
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
            if (!ifOpen || commandRunning || !RequireFloorSelection()) return;
            if (!basePointConfirmed)
            {
                ui.WriteCmdLine("请指定本层底图基点；各层应选取同一轴网交点。", null, null, true);
                return;
            }
            int cnt = 0;

            // 优先使用手动拾取结果，其次使用智能识别结果
            if (axisPenId.Count > 0 && axisEleList.Count > 0) { ProcessAxis(); cnt++; }
            else if (ConvertedAxisLines.Count > 0) { cnt++; }  // 智能识别已生成轴网

            if (wallLayerIds.Count > 0) { ProcessWalls(); cnt++; }
            else if (ConvertedWallLines.Count > 0) { cnt++; }  // 智能识别已生成墙线

            if (textLayerIds.Count > 0) { ProcessOpenings(); cnt++; }
            else if (ExtractedTexts.Count > 0) { double.TryParse(txtSill.Text, out UserSillHeight); cnt++; }  // 智能识别

            if (cnt == 0) { ui.WriteCmdLine("请先使用智能识别或手动指定至少一项提取。", null, null, true); return; }
            IfCanceled = false; this.Close();
        }
        private void btnCancel_Click(object sender, RoutedEventArgs e) { IfCanceled = true; this.Close(); }
        protected override void OnClosing(CancelEventArgs e) { if (commandRunning) { e.Cancel = true; return; } _inst = null; base.OnClosing(e); }
        #endregion
    }
}
