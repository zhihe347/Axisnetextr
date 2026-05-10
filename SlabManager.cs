using EBAPI.Core;
using GuiDB;

namespace Axisnetextr
{
    [CommandType("Complex", "05. 楼板生成")]
    public class Cmd_05_SlabManager : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            if (PlugIn_SlabManager._inst != null)
            {
                PlugIn_SlabManager._inst.Activate();
                return Result.Succeeded;
            }

            commandData.UI.RunInMainThread(() =>
            {
                try
                {
                    PlugIn_SlabManager win = new PlugIn_SlabManager(commandData);
                    win.Show();
                }
                catch
                {
                }
            });

            return Result.Succeeded;
        }
    }
}