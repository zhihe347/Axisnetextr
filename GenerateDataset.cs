using EBAPI.Core;
using GuiDB;
using System;
using System.Collections.Generic;
using System.IO;

namespace Axisnetextr
{
    [CommandType("Complex", "07. 数据集生成")]
    public class Cmd_07_GenerateDataset : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            Document doc = commandData.Document; // 确保获取到当前文档
            View activeView = doc.ActiveView2D;
            if (activeView == null) return Result.Failed;

            // 1. 获取当前平面的所有墙和洞口
            List<EbWallPanel> allWalls = new List<EbWallPanel>();
            List<EbWallHole> allHoles = new List<EbWallHole>();

            foreach (DbElement ele in doc.GetElements(activeView))
            {
                if (ele is EbWallPanel wp && wp.ConPts != null && wp.ConPts.Count >= 2 && wp.WallLength >= 100.0)
                    allWalls.Add(wp);
                else if (ele is EbWallHole hole && hole.ConPts != null)
                    allHoles.Add(hole);
            }

            if (allWalls.Count == 0) return Result.Failed;

            // 2. 设定保存路径
            string saveDirectory = @"F:\DATE-WALL";
            if (!Directory.Exists(saveDirectory))
            {
                Directory.CreateDirectory(saveDirectory);
            }

            // 3. 执行数据增强裂变 (每面墙裂变 50 次，加入不同的长度噪声)
            Random rnd = new Random();
            int fileCounter = 0;

            foreach (var targetWall in allWalls)
            {
                for (int i = 0; i < 50; i++)
                {
                    // 产生 -300mm 到 +300mm 的随机长度噪声
                    double randomNoise = (rnd.NextDouble() * 600.0) - 300.0;

                    // 调用提取器获取矩阵
                    WallStateData stateData = WallStateExtractor.ExtractStateMatrix(targetWall, allWalls, allHoles, randomNoise);

                    // 将随机数后缀加到 ID 上，确保数据唯一性
                    stateData.wall_id = $"{targetWall.UniqueId}_var_{i}";

                    // 写入本地文件
                    string jsonContent = stateData.ToJsonString();
                    string filePath = Path.Combine(saveDirectory, $"wall_state_{fileCounter:D4}.json");
                    File.WriteAllText(filePath, jsonContent);

                    fileCounter++;
                }
            }

            // 提示用户
            commandData.UI.RunInMainThread(() =>
            {
                System.Windows.MessageBox.Show($"高质量合成数据集生成完毕！\n共生成 {fileCounter} 份数据。\n路径：{saveDirectory}");
            });

            return Result.Succeeded;
        }
    }
}