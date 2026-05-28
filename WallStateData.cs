using System;
using System.Text;

namespace Axisnetextr
{
    // 定义将要传给 Python DRL 训练的全新数据结构
    public class WallStateData
    {
        public string wall_id { get; set; }
        public double total_length { get; set; }
        public double resolution { get; set; }

        // 四大核心拓扑通道
        public int[] channel_geometry { get; set; }
        public int[] channel_holes { get; set; }
        public int[] channel_nodes { get; set; }
        public int[] channel_mechanics { get; set; }

        // 纯原生、防报错的 JSON 序列化方法
        public string ToJsonString()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"wall_id\": \"{wall_id}\",");
            sb.AppendLine($"  \"total_length\": {total_length:F1},");
            sb.AppendLine($"  \"resolution\": {resolution:F1},");
            sb.AppendLine($"  \"state_matrix\": {{");
            sb.AppendLine($"    \"channel_geometry\": [{string.Join(",", channel_geometry)}],");
            sb.AppendLine($"    \"channel_holes\": [{string.Join(",", channel_holes)}],");
            sb.AppendLine($"    \"channel_nodes\": [{string.Join(",", channel_nodes)}],");
            sb.AppendLine($"    \"channel_mechanics\": [{string.Join(",", channel_mechanics)}]");
            sb.AppendLine($"  }}");
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}