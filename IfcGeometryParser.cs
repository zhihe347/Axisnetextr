using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Axisnetextr
{
    /// <summary>
    /// IFC 几何解析器 — 提取 IFC2x3/IFC4 中的拉伸体几何（墙/板/柱）
    /// 只解析几何形状，不处理完整的 BIM 语义
    /// </summary>
    public class IfcGeometryParser
    {
        public List<float> Vertices = new List<float>();
        public List<int> Triangles = new List<int>();
        public int ElementCount;

        // IFC 实体：ifc_id → type_name
        private Dictionary<string, string> _entityTypes = new Dictionary<string, string>();
        // ifc_id → 属性行（原始文本）
        private Dictionary<string, string> _entityLines = new Dictionary<string, string>();
        // 引用解析：引用id → 实际id
        private Dictionary<string, string> _refMap = new Dictionary<string, string>();
        // 拉伸体：ifc_id → (轮廓点, 拉伸高度, 方向Z, 位置矩阵)
        private class Extrusion
        {
            public List<(double X, double Y)> Profile = new List<(double X, double Y)>();
            public double Depth;
            public double DirX, DirY, DirZ;
            public double PosX, PosY, PosZ;
            public double RefDirX, RefDirY, RefDirZ; // 局部X轴
        }
        private Dictionary<string, Extrusion> _extrusions = new Dictionary<string, Extrusion>();

        public bool LoadIfc(string filePath, int maxFaces = 100000)
        {
            try
            {
                string text = File.ReadAllText(filePath);
                // IFC 文件通常用 ISO-8859-1 或 UTF-8
                if (text[0] != 'I' && text[1] != 'S')
                {
                    text = File.ReadAllText(filePath, System.Text.Encoding.GetEncoding("ISO-8859-1"));
                }

                ParseEntities(text);
                ResolveExtrusions();
                GenerateTriangles();

                return Vertices.Count > 0;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[IFC] Parse error: " + ex.Message);
                return false;
            }
        }

        private void ParseEntities(string text)
        {
            // 用正则匹配每个实体: #ID= TYPE(...);
            var pattern = @"#(\d+)\s*=\s*([A-Z0-9_]+)\s*\(([^;]*)\)\s*;";
            var matches = Regex.Matches(text, pattern, RegexOptions.Singleline);

            foreach (Match m in matches)
            {
                string id = m.Groups[1].Value;
                string type = m.Groups[2].Value;
                string body = m.Groups[3].Value;
                _entityTypes[id] = type;
                _entityLines[id] = body;

                // 只处理建筑构件类型
                if (type == "IFCWALLSTANDARDCASE" || type == "IFCWALL" ||
                    type == "IFCSLAB" || type == "IFCSLABSTANDARDCASE" ||
                    type == "IFCCOLUMN" || type == "IFCBEAM" ||
                    type == "IFCEXTRUDEDAREASOLID" ||
                    type == "IFCARBITRARYCLOSEDPROFILEDEF" ||
                    type == "IFCARBITRARYPROFILEDEFWITHVOIDS" ||
                    type == "IFCRECTANGLEPROFILEDEF" ||
                    type == "IFCCIRCLEPROFILEDEF" ||
                    type == "IFCAXIS2PLACEMENT3D" ||
                    type == "IFCCARTESIANPOINT" ||
                    type == "IFCDIRECTION" ||
                    type == "IFCPOLYLINE" ||
                    type == "IFCLOCALPLACEMENT" ||
                    type == "IFCSHAPEREPRESENTATION" ||
                    type == "IFCPRODUCTDEFINITIONSHAPE" ||
                    type == "IFCBOOLEANCLIPPINGRESULT")
                {
                    // Extract IFCEXTRUDEDAREASOLID parameters
                    if (type == "IFCEXTRUDEDAREASOLID")
                    {
                        ParseExtrudedAreaSolid(id, body);
                    }
                }
            }

            // 建立构件 → 拉伸体的关联
            foreach (var kv in _entityTypes)
            {
                string id = kv.Key;
                string type = kv.Value;
                if (type == "IFCWALLSTANDARDCASE" || type == "IFCWALL" ||
                    type == "IFCSLAB" || type == "IFCSLABSTANDARDCASE" ||
                    type == "IFCCOLUMN" || type == "IFCBEAM")
                {
                    LinkElementToExtrusion(id, _entityLines[id]);
                }
            }
        }

        private void ParseExtrudedAreaSolid(string id, string body)
        {
            // 格式: #profile, #placement, #direction, depth
            // 或者复杂的多层引用
            var parts = SplitIfcArgs(body);
            if (parts.Count < 4) return;

            var ext = new Extrusion();
            string profileRef = parts[0];
            string placementRef = parts[1];
            string directionRef = parts[2];
            double.TryParse(parts[3].Replace("'", ""), out ext.Depth);

            // 解析方向
            if (_entityLines.TryGetValue(directionRef, out string dirBody))
            {
                var dirParts = SplitIfcArgs(dirBody);
                if (dirParts.Count >= 3)
                {
                    double.TryParse(dirParts[0].Replace("'", ""), out ext.DirX);
                    double.TryParse(dirParts[1].Replace("'", ""), out ext.DirY);
                    double.TryParse(dirParts[2].Replace("'", ""), out ext.DirZ);
                }
            }

            // 解析位置
            ResolvePlacement(placementRef, ext);

            // 解析轮廓
            ResolveProfile(profileRef, ext);

            if (ext.Profile.Count >= 3 && ext.Depth > 0.01)
            {
                _extrusions[id] = ext;
            }
        }

        private void ResolvePlacement(string placementRef, Extrusion ext)
        {
            // 追踪 IFCAXIS2PLACEMENT3D → IFCARBITRARYCLOSEDPROFILEDEF ...
            // 简化：只处理直接的 IFCAXIS2PLACEMENT3D
            if (!_entityLines.TryGetValue(placementRef, out string body)) return;

            var parts = SplitIfcArgs(body);
            if (parts.Count < 2) return;

            // 位置点
            string ptRef = parts[0];
            if (_entityLines.TryGetValue(ptRef, out string ptBody))
            {
                var ptParts = SplitIfcArgs(ptBody);
                if (ptParts.Count >= 3)
                {
                    double.TryParse(ptParts[0].Replace("'", ""), out ext.PosX);
                    double.TryParse(ptParts[1].Replace("'", ""), out ext.PosY);
                    double.TryParse(ptParts[2].Replace("'", ""), out ext.PosZ);
                }
            }

            // RefDirection (局部X轴)
            if (parts.Count >= 3)
            {
                string refDirRef = parts[2];
                if (_entityLines.TryGetValue(refDirRef, out string refBody))
                {
                    var refParts = SplitIfcArgs(refBody);
                    if (refParts.Count >= 2)
                    {
                        double.TryParse(refParts[0].Replace("'", ""), out ext.RefDirX);
                        double.TryParse(refParts[1].Replace("'", ""), out ext.RefDirY);
                        if (refParts.Count >= 3)
                            double.TryParse(refParts[2].Replace("'", ""), out ext.RefDirZ);
                    }
                }
            }
        }

        private void ResolveProfile(string profileRef, Extrusion ext)
        {
            if (!_entityLines.TryGetValue(profileRef, out string body)) return;
            _entityTypes.TryGetValue(profileRef, out string type);
            if (type == null) type = "";

            if (type == "IFCARBITRARYCLOSEDPROFILEDEF" ||
                type == "IFCARBITRARYPROFILEDEFWITHVOIDS")
            {
                // 轮廓 → IFCPOLYLINE → 点列表
                var parts = SplitIfcArgs(body);
                if (parts.Count >= 2)
                {
                    string polyRef = parts[1]; // IFCPOLYLINE
                    if (_entityLines.TryGetValue(polyRef, out string polyBody))
                    {
                        var polyParts = SplitIfcArgs(polyBody);
                        if (polyParts.Count >= 2)
                        {
                            // 点列表
                            string ptsList = polyParts[1];
                            var ptRefs = SplitIfcArgs(ptsList);
                            foreach (string ptRef in ptRefs)
                            {
                                if (_entityLines.TryGetValue(ptRef, out string ptBody2))
                                {
                                    var coords = SplitIfcArgs(ptBody2);
                                    if (coords.Count >= 2)
                                    {
                                        double.TryParse(coords[0].Replace("'", ""), out double px);
                                        double.TryParse(coords[1].Replace("'", ""), out double py);
                                        ext.Profile.Add((px, py));
                                    }
                                }
                            }
                        }
                    }
                }
            }
            else if (type == "IFCRECTANGLEPROFILEDEF")
            {
                // 矩形: XDim, YDim
                var parts = SplitIfcArgs(body);
                if (parts.Count >= 2)
                {
                    double.TryParse(parts[0].Replace("'", ""), out double w);
                    double.TryParse(parts[1].Replace("'", ""), out double h);
                    ext.Profile.Add((-w / 2, -h / 2));
                    ext.Profile.Add((w / 2, -h / 2));
                    ext.Profile.Add((w / 2, h / 2));
                    ext.Profile.Add((-w / 2, h / 2));
                }
            }
            else if (type == "IFCCIRCLEPROFILEDEF")
            {
                var parts = SplitIfcArgs(body);
                if (parts.Count >= 1)
                {
                    double.TryParse(parts[0].Replace("'", ""), out double r);
                    int segs = 16;
                    for (int i = 0; i < segs; i++)
                    {
                        double a = Math.PI * 2 * i / segs;
                        ext.Profile.Add((Math.Cos(a) * r, Math.Sin(a) * r));
                    }
                }
            }
        }

        private void LinkElementToExtrusion(string elemId, string body)
        {
            // 构件 → IFCREPRESENTATION → IFCSHAPEREPRESENTATION → IFCEXTRUDEDAREASOLID
            // 简化：在 body 中查找所有 #数字 引用，尝试匹配到已知的拉伸体
            var refIds = Regex.Matches(body, @"#(\d+)");
            foreach (Match m in refIds)
            {
                string refId = m.Groups[1].Value;
                if (_extrusions.TryGetValue(refId, out var ext))
                {
                    _refMap[elemId] = refId;
                    return;
                }
            }
        }

        private void ResolveExtrusions()
        {
            // 用 refMap 找到每个构件的拉伸体
            foreach (var kv in _refMap)
            {
                if (_extrusions.TryGetValue(kv.Value, out var ext))
                {
                    AddExtrusionTriangles(ext);
                    ElementCount++;
                }
            }
        }

        private void AddExtrusionTriangles(Extrusion ext)
        {
            int n = ext.Profile.Count;
            if (n < 3) return;

            // 底/顶面中心
            double cx = 0, cy = 0;
            foreach (var p in ext.Profile) { cx += p.X; cy += p.Y; }
            cx /= n; cy /= n;

            // 为底面和顶面三角剖分
            // 简化：只生成拉伸方向为Z的几何（最常见情况）
            // 将 2D 轮廓拉伸到 3D
            double z0 = ext.PosZ;
            double z1 = ext.PosZ + ext.Depth;

            for (int i = 1; i < n - 1; i++)
            {
                // 顶面 (法向朝上)
                AddTriangle3D(ext, 0, i, i + 1, z1);
                // 底面 (法向朝下)
                AddTriangle3D(ext, 0, i + 1, i, z0);
            }

            // 侧面
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double x1 = ext.Profile[i].X, y1 = ext.Profile[i].Y;
                double x2 = ext.Profile[j].X, y2 = ext.Profile[j].Y;
                AddQuad3D(ext, x1, y1, x2, y2, z0, z1);
            }
        }

        private void AddTriangle3D(Extrusion ext, int i0, int i1, int i2, double z)
        {
            double x0 = ext.Profile[i0].X, y0 = ext.Profile[i0].Y;
            double x1 = ext.Profile[i1].X, y1 = ext.Profile[i1].Y;
            double x2 = ext.Profile[i2].X, y2 = ext.Profile[i2].Y;
            AddVertex(x0 + ext.PosX, y0 + ext.PosY, z);
            AddVertex(x1 + ext.PosX, y1 + ext.PosY, z);
            AddVertex(x2 + ext.PosX, y2 + ext.PosY, z);
        }

        private void AddQuad3D(Extrusion ext, double x1, double y1, double x2, double y2, double z0, double z1)
        {
            int b = Vertices.Count / 3;
            AddVertex(x1 + ext.PosX, y1 + ext.PosY, z0);
            AddVertex(x2 + ext.PosX, y2 + ext.PosY, z0);
            AddVertex(x2 + ext.PosX, y2 + ext.PosY, z1);
            AddVertex(x1 + ext.PosX, y1 + ext.PosY, z1);
            Triangles.Add(b); Triangles.Add(b + 1); Triangles.Add(b + 2);
            Triangles.Add(b); Triangles.Add(b + 2); Triangles.Add(b + 3);
        }

        private void AddVertex(double x, double y, double z)
        {
            Vertices.Add((float)x);
            Vertices.Add((float)y);
            Vertices.Add((float)z);
        }

        private void GenerateTriangles()
        {
            // 如果 RefMap 为空（没有构件直接关联），直接使用所有拉伸体
            if (_refMap.Count == 0 && _extrusions.Count > 0)
            {
                foreach (var ext in _extrusions.Values)
                {
                    AddExtrusionTriangles(ext);
                    ElementCount++;
                }
            }
        }

        /// <summary>分割 IFC 参数列表，处理嵌套括号和引号</summary>
        private static List<string> SplitIfcArgs(string args)
        {
            var result = new List<string>();
            int depth = 0;
            int start = 0;
            bool inQuote = false;

            for (int i = 0; i < args.Length; i++)
            {
                char c = args[i];
                if (c == '\'' && !inQuote) inQuote = true;
                else if (c == '\'' && inQuote) inQuote = false;
                else if (c == '(' && !inQuote) depth++;
                else if (c == ')' && !inQuote) depth--;
                else if (c == ',' && depth == 0 && !inQuote)
                {
                    string part = args.Substring(start, i - start).Trim();
                    if (part.Length > 0)
                        result.Add(part);
                    start = i + 1;
                }
            }

            if (start < args.Length)
            {
                string part = args.Substring(start).Trim();
                // 去掉尾部可能的多余括号
                while (part.EndsWith(")") && !part.StartsWith("("))
                    part = part.Substring(0, part.Length - 1).Trim();
                if (part.Length > 0)
                    result.Add(part);
            }

            return result;
        }
    }
}
