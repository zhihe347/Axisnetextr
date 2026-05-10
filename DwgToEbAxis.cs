using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using System;
using System.Collections.Generic;

namespace Axisnetextr
{
    [CommandType("Complex", "02. 提取轴网")]
    public class DwgToEbAxis : IExternalCommand
    {
        private List<DbElement> axisLines = new List<DbElement>();
        private const string AXIS_LAYER_NAME = "S-AXIS";

        public Result Execute(ExternalCommandData commandData)
        {
            UserInterface ui = commandData.UI;
            Document doc = commandData.Document;

            if (PlugIn_Arch_Axis._inst != null) return Result.Succeeded;

            if (doc.ActiveView2D == null)
            {
                ui.WriteCmdLine("请转到楼层或平面视图使用此功能。", null, null, true);
                return Result.Cancelled;
            }

            using (new Transaction("规则轴网识别与全楼层同步"))
            {
                TransManager.TransClose = true;

                if (doc.ActiveView2D.VSort == ViewSort.DrawView)
                {
                    ui.WriteCmdLine("普通视图下识别会导致构件丢失，请转到楼层平面视图。", null, null, true);
                    return Result.Cancelled;
                }

                ui.RunInMainThread(() =>
                {
                    try
                    {
                        var dlg = new PlugIn_Arch_Axis(commandData);
                        ui.ShowWindow(dlg, true);
                    }
                    catch (Exception ex)
                    {
                        ui.WriteCmdLine($"打开窗口失败: {ex.Message}", null, null, true);
                    }
                });

                axisLines = PlugIn_Arch_Axis.convertedAxisLines;

                if (PlugIn_Arch_Axis.IfCanceled || axisLines.Count == 0)
                {
                    return Result.Succeeded;
                }

                InsertAxisToAllFloors(commandData);
                return Result.Succeeded;
            }
        }

        private void InsertAxisToAllFloors(ExternalCommandData commandData)
        {
            UserInterface ui = commandData.UI;
            Document doc = commandData.Document;

            int axisLayerId = GetOrCreateAxisLayer(doc);

            DbPt pt = ui.PickPoint("指定轴网插入点<空格插入到原点>：", out string userInput);
            if (pt == null) pt = new DbPt(0, 0);

            // ==========================================
            // 核心：获取项目中所有的楼层平面
            // ==========================================
            var floorViewElements = doc.GetViews(ViewFilter.FloorView);
            if (floorViewElements == null || floorViewElements.Count == 0)
            {
                ui.WriteCmdLine("警告：未找到任何楼层平面，无法同步轴网，已将轴网赋予当前视图！", null, null, true);

                // 降级处理：如果没有找到楼层，只赋予到当前视图
                List<DbElement> linesToAdd = new List<DbElement>();
                foreach (DbElement line in axisLines)
                {
                    DbElement lineCopy = line.EleCopy(true);
                    lineCopy.EleMove(pt.X, pt.Y);
                    lineCopy.LayerId = axisLayerId;
                    linesToAdd.Add(lineCopy);
                }
                doc.AddElements(linesToAdd);
            }
            else
            {
                int totalAdded = 0;
                // 遍历每一个楼层视图，将轴网注入
                foreach (var viewElem in floorViewElements)
                {
                    View targetView = doc.GetViewByUniqueId(viewElem.UniqueId);
                    if (targetView == null) continue;

                    List<DbElement> linesToAdd = new List<DbElement>();
                    foreach (DbElement line in axisLines)
                    {
                        // 参数 true 代表强制生成全新的 UniqueId，防止图元跨视图冲突
                        DbElement lineCopy = line.EleCopy(true);
                        lineCopy.EleMove(pt.X, pt.Y);
                        lineCopy.LayerId = axisLayerId;
                        linesToAdd.Add(lineCopy);
                    }

                    // 将该批次的轴网图元写入对应的楼层视图
                    doc.AddElements(linesToAdd, targetView);
                    totalAdded += linesToAdd.Count;
                }

                ui.WriteCmdLine($"已将轴网同步映射到 {floorViewElements.Count} 个楼层平面中。", null, null, false);
            }

            TransManager.TransClose = false;
            ui.RedrawAllViews(); // 刷新所有视图显示最新效果
        }

        private int GetOrCreateAxisLayer(Document doc)
        {
            int axisLayerId = doc.GetLayer(AXIS_LAYER_NAME).LayerId;
            if (axisLayerId == 0)
            {
                Layer axisLayer = new Layer(AXIS_LAYER_NAME, 7, 0, 0, LayerType.CurProject);
                axisLayerId = doc.AddLayer(axisLayer);
            }
            return axisLayerId;
        }
    }
}