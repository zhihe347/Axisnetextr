using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    [CommandType("Complex", "04. 门窗生成")]
    public class Cmd_04_GenOpenings : IExternalCommand
    {
        private const double SEARCH_RADIUS = 3000.0;

        public Result Execute(ExternalCommandData commandData)
        {
            UserInterface ui = commandData.UI;
            Document doc = commandData.Document;

            if (PlugIn_GenWallHole._inst != null)
            {
                return Result.Succeeded;
            }

            View targetFloorView = null;

            // 1：严格锁定当前操作的物理楼层视图
            if (doc.ActiveView2D != null && doc.ActiveView2D.VSort == ViewSort.FloorView)
            {
                targetFloorView = doc.ActiveView2D;
            }
            else
            {
                ui.WriteCmdLine("【警告】当前不是标准的楼层平面视图，尝试自动定位楼层...", null, null, true);
                var floors = doc.GetViews(ViewFilter.FloorView);
                if (floors != null && floors.Count > 0)
                {
                    targetFloorView = doc.GetViewByUniqueId(floors[0].UniqueId);
                }
            }

            if (targetFloorView == null)
            {
                ui.WriteCmdLine("【失败】未能定位到合法的物理楼层视图，无法生成门窗！", null, null, true);
                return Result.Cancelled;
            }

            // 2：精准获取当前楼层在整个 BIM 空间中的绝对底标高 (Z 轴基准)
            double floorBotElev = 0.0;
            try
            {
                // 获取视图绑定的真实物理高程，如果API无直接属性，通过视图包围盒或楼层参数获取
                floorBotElev = targetFloorView.BotLevel;
            }
            catch
            {
                ui.WriteCmdLine("【警告】无法直接读取视图标高，强制默认为 0，多楼层操作可能异常。", null, null, true);
            }

            ui.RunInMainThread(() =>
            {
                try
                {
                    ui.ShowWindow(new PlugIn_GenWallHole(commandData), true);
                }
                catch
                {
                }
            });

            if (PlugIn_GenWallHole.IfCanceled)
            {
                return Result.Succeeded;
            }

            ui.WriteCmdLine("【交互提示】：请拾取轴网交点作为放置基准(务必与生成墙板时拾取的基点保持一致)：", null, null, false);
            DbPt insertPt = ui.PickPoint("拾取轴网交点：", out string userInput);

            if (insertPt == null)
            {
                return Result.Cancelled;
            }

            using (new Transaction($"门窗洞口生成与自动切割 (标高 {floorBotElev}mm)"))
            {
                TransManager.TransClose = true;

                // 从 UI 缓存中安全接收 CAD 提取数据
                List<DbElement> texts = PlugIn_GenWallHole.extractedTexts;
                List<DbElement> doorGraphics = PlugIn_GenWallHole.extractedDoorGraphics;
                List<DbElement> windowGraphics = PlugIn_GenWallHole.extractedWindowGraphics;
                double sillHeight = PlugIn_GenWallHole.UserSillHeight;

                ui.WriteCmdLine($"【诊断】共提取到 文字:{texts.Count}个, 门图形:{doorGraphics.Count}个, 窗图形:{windowGraphics.Count}个", null, null, false);

                if (texts.Count == 0)
                {
                    ui.WriteCmdLine("【失败】未提取到任何文字，程序终止。", null, null, false);
                    return Result.Cancelled;
                }

                DbPt uiBase = PlugIn_GenWallHole.ptBase;
                double shiftX = insertPt.X - uiBase.X;
                double shiftY = insertPt.Y - uiBase.Y;

                // 3：带 Z 轴高程隔离的宿主墙板提取
                // 确保我们在三层提取的窗户，只会寻找三层的墙板进行附着切割！
                List<EbWallPanel> existingWalls = new List<EbWallPanel>();
                foreach (DbElement ele in doc.GetElements(targetFloorView))
                {
                    if (ele is EbWallPanel wall && wall.ConPts.Count >= 2)
                    {
                        // 判定这堵墙是否真的属于当前楼层的物理空间 (容差 500mm 防误差)
                        if (Math.Abs(wall.BotBaseElev - floorBotElev) < 500.0)
                        {
                            existingWalls.Add(wall);
                        }
                    }
                }

                if (existingWalls.Count == 0)
                {
                    ui.WriteCmdLine($"【失败】当前视图(高程 {floorBotElev})中没有找到任何匹配的 EbWallPanel 墙板，请检查是否已生成骨架。", null, null, true);
                    return Result.Cancelled;
                }

                int holeCount = 0;
                List<DbElement> finalHoles = new List<DbElement>();

                foreach (DbElement txtEle in texts)
                {
                    string markStr = txtEle.Texts[0].TextStr.ToUpper().Replace(" ", "").Replace("-", "");
                    var match = System.Text.RegularExpressions.Regex.Match(markStr, @"([A-Z]+)(\d{4})");

                    if (!match.Success)
                    {
                        continue;
                    }
                    string sizeStr = match.Groups[2].Value;
                    double width = double.Parse(sizeStr.Substring(0, 2)) * 100.0;
                    double height = double.Parse(sizeStr.Substring(2, 2)) * 100.0;


                    //注入当前楼层的绝对高程 floorBotElev
                    DbPt txtPt = new DbPt((txtEle.EleArea.MinX + txtEle.EleArea.MaxX) / 2.0 + shiftX,
                                          (txtEle.EleArea.MinY + txtEle.EleArea.MaxY) / 2.0 + shiftY, floorBotElev);

                    double minDoorDist = double.MaxValue;
                    foreach (var dg in doorGraphics)
                    {
                        double cX = (dg.EleArea.MinX + dg.EleArea.MaxX) / 2.0 + shiftX;
                        double cY = (dg.EleArea.MinY + dg.EleArea.MaxY) / 2.0 + shiftY;
                        double d = Math.Sqrt(((cX - txtPt.X) * (cX - txtPt.X)) + ((cY - txtPt.Y) * (cY - txtPt.Y)));
                        if (d < minDoorDist) minDoorDist = d;
                    }

                    double minWinDist = double.MaxValue;
                    foreach (var wg in windowGraphics)
                    {
                        double cX = (wg.EleArea.MinX + wg.EleArea.MaxX) / 2.0 + shiftX;
                        double cY = (wg.EleArea.MinY + wg.EleArea.MaxY) / 2.0 + shiftY;
                        double d = Math.Sqrt(((cX - txtPt.X) * (cX - txtPt.X)) + ((cY - txtPt.Y) * (cY - txtPt.Y)));
                        if (d < minWinDist) minWinDist = d;
                    }

                    bool isDoor = true;
                    if (minDoorDist < minWinDist && minDoorDist < SEARCH_RADIUS)
                    {
                        isDoor = true;
                    }
                    else if (minWinDist < minDoorDist && minWinDist < SEARCH_RADIUS)
                    {
                        isDoor = false;
                    }
                    else
                    {
                        if (markStr.Contains("C") || markStr.Contains("M"))
                        {
                            isDoor = markStr.Contains("M");
                        }
                    }

                    EbWallPanel closestWall = null;
                    double minWallDist = SEARCH_RADIUS;
                    DbPt projCenter = null;
                    DbPt wallDir = null;
                    double wallThick = 200.0;

                    foreach (EbWallPanel wall in existingWalls)
                    {
                        DbPt wSt = wall.ConPts[0];
                        DbPt wEd = wall.ConPts[1];

                        double dx = wEd.X - wSt.X;
                        double dy = wEd.Y - wSt.Y;
                        double len = Math.Sqrt(dx * dx + dy * dy);

                        if (len < 1.0)
                        {
                            continue;
                        }

                        DbPt dir = new DbPt(dx / len, dy / len, 0);
                        double dist = PointToLineDistance(txtPt, wSt, wEd);

                        if (dist < minWallDist)
                        {
                            minWallDist = dist;
                            closestWall = wall;
                            wallDir = dir;
                            wallThick = wall.Thickness;

                            // 计算投影点，并强制赋予当前楼层的绝对高程 Z
                            double tProj = ((txtPt.X - wSt.X) * dx + (txtPt.Y - wSt.Y) * dy) / (len * len);
                            projCenter = new DbPt(wSt.X + tProj * dx, wSt.Y + tProj * dy, floorBotElev);
                        }
                    }

                    if (closestWall != null && projCenter != null && wallDir != null)
                    {
                        // 建立三维控制点，确保门窗被钉死在当前楼层的标高之上！
                        DbPt opStPt = new DbPt(projCenter.X - wallDir.X * (width / 2.0), projCenter.Y - wallDir.Y * (width / 2.0), floorBotElev);
                        DbPt opEdPt = new DbPt(projCenter.X + wallDir.X * (width / 2.0), projCenter.Y + wallDir.Y * (width / 2.0), floorBotElev);

                        EbWallHole newHole = new EbWallHole(opStPt, opEdPt, floorBotElev)
                        {
                            IsDoor = isDoor,
                            OpeningWidth = width,
                            OpeningHeight = height,
                            SillHeight = isDoor ? 0.0 : sillHeight,
                            WallThickness = wallThick
                        };

                        newHole.Activate();
                        newHole.CalSolid();
                        finalHoles.Add(newHole);
                        holeCount++;
                    }
                }

                if (finalHoles.Count > 0)
                {
                    doc.AddElements(finalHoles, targetFloorView);

                    // 对找到的同层墙板执行强制三维布尔切割！
                    List<DbElement> regeneratedWalls = new List<DbElement>();
                    List<DbElement> oldWallsToRemove = new List<DbElement>();

                    foreach (EbWallPanel wall in existingWalls)
                    {
                        EbWallPanel newWall = (EbWallPanel)wall.EleCopy(false);
                        newWall.Activate();
                        newWall.ElePreCut();
                        newWall.EleCut();
                        newWall.CalSolid();

                        regeneratedWalls.Add(newWall);
                        oldWallsToRemove.Add(wall);
                    }

                    doc.RemoveElements(oldWallsToRemove);
                    doc.AddElements(regeneratedWalls, targetFloorView);
                }

                TransManager.TransClose = false;
                ui.RedrawAllViews();
                ui.WriteCmdLine($"第四步跨层高程修复完毕！在标高 {floorBotElev}mm 成功生成 {holeCount} 个门窗洞口。", null, null, false);
                return Result.Succeeded;
            }
        }

        // =========================================================
        // 几何学距离投影算法 (二维X-Y平面寻路，过滤 Z 轴干扰)
        // =========================================================
        private double PointToLineDistance(DbPt pt, DbPt p1, DbPt p2)
        {
            double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y));
            if (l2 == 0)
            {
                return Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y)));
            }

            double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
            DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);

            return Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y)));
        }
    }
}