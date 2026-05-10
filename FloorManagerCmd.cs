using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Axisnetextr
{
    [CommandType("Complex", "01. 楼层管理")]
    public class FloorManager : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            UserInterface ui = commandData.UI;
            Document doc = commandData.Document;

            ObservableCollection<FloorItem> finalFloors = null;
            bool isConfirmed = false;

            ui.RunInMainThread(() =>
            {
                try
                {
                    FloorManagerWindow window = new FloorManagerWindow();
                    if (System.Windows.Application.Current != null)
                        window.Owner = System.Windows.Application.Current.MainWindow;

                    ui.ShowWindow(window, true);

                    if (window.IsConfirmed)
                    {
                        isConfirmed = true;
                        finalFloors = window.FloorList;
                    }
                }
                catch (Exception ex)
                {
                    ui.WriteCmdLine($"UI加载失败: {ex.Message}", null, null, true);
                }
            });

            if (!isConfirmed || finalFloors == null || finalFloors.Count == 0) return Result.Cancelled;

            using (new Transaction("批量创建楼层与底层清理"))
            {
                // 【第一步】：收集所有旧楼层平面的唯一ID (ViewElement)
                List<string> oldViewIds = new List<string>();
                var oldViewElements = doc.GetViews(ViewFilter.FloorView);
                if (oldViewElements != null)
                {
                    foreach (var ve in oldViewElements) oldViewIds.Add(ve.UniqueId);
                }

                // 【第二步】：生成新楼层，并记录第一个建好的楼层
                View firstNewView = null;
                int successCount = 0;
                foreach (var floor in finalFloors)
                {
                    try
                    {
                        View newView = doc.CreateFloorView(floor.TopElevation, floor.BottomElevation, floor.Name, "Floor");
                        if (firstNewView == null) firstNewView = newView;
                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        ui.WriteCmdLine($"创建楼层 [{floor.Name}] 失败: {ex.Message}", null, null, true);
                    }
                }

                // 【第三步】：将活动视角强制切换到新楼层，释放对旧楼层的锁定
                if (firstNewView != null)
                {
                    try { ui.OpenView(firstNewView, true); } catch { }
                }

                // 【第四步】：通过 UniqueId 获取完整 View 对象，从底层彻底删除
                int deleteCount = 0;
                foreach (var uid in oldViewIds)
                {
                    try
                    {
                        View viewToDelete = doc.GetViewByUniqueId(uid);
                        if (viewToDelete != null)
                        {
                            doc.DeleteView(viewToDelete);
                            deleteCount++;
                        }
                    }
                    catch (Exception)
                    {
                        // 忽略系统级只读视图
                    }
                }

                ui.WriteCmdLine($"成功创建 {successCount} 个新楼层.", null, null, false);
            }

            return Result.Succeeded;
        }
    }
}