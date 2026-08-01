using System;
using System.Collections.Generic;
using System.IO;

namespace Axisnetextr
{
    /// <summary>
    /// 3D 扫描数据 — 支持 PJ3（扫描仪原始格式）和 STL
    /// PJ3 格式: 128B头 + 0xBF AF 6F 5F标记 + 28B/点(XYZ+NxNyNz+标记)
    /// </summary>
    public class ScanMeshData
    {
        public List<float> Vertices = new List<float>();
        public List<int> Triangles = new List<int>();
        public int OriginalPointCount;
        public int SimplifiedPointCount;
        public double BBoxMinX, BBoxMaxX, BBoxMinY, BBoxMaxY, BBoxMinZ, BBoxMaxZ;

        public bool LoadFile(string filePath, int maxPoints = 100000)
        {
            string ext = Path.GetExtension(filePath).ToLower();
            if (ext == ".pj3")
                return LoadPj3(filePath, maxPoints);
            else if (ext == ".stl")
                return LoadStl(filePath, maxPoints);
            return false;
        }

        // ================================================================
        //  PJ3 解析 — 扫描仪原始格式
        // ================================================================
        private bool LoadPj3(string filePath, int maxPoints)
        {
            try
            {
                byte[] data = File.ReadAllBytes(filePath);
                if (data.Length < 200) return false;

                // 查找数据段标记 0xBF 0xAF 0x6F 0x5F
                int dataStart = -1;
                for (int i = 0; i < data.Length - 4; i++)
                {
                    if (data[i] == 0xBF && data[i + 1] == 0xAF &&
                        data[i + 2] == 0x6F && data[i + 3] == 0x5F)
                    {
                        // 跳过标记后的4字节计数，数据从 +8 开始
                        dataStart = i + 8;
                        break;
                    }
                }
                if (dataStart < 0) return false;

                // 判断记录大小：大文件(>500KB)=28B点云，小文件=40B站点
                int recSize = data.Length > 500000 ? 28 : 40;
                int totalRecords = (data.Length - dataStart) / recSize;
                if (totalRecords <= 0) return false;
                OriginalPointCount = totalRecords;

                // 采样
                int step = Math.Max(1, totalRecords / maxPoints);
                int loaded = 0;
                _bboxInit = false;

                for (int i = 0; i < totalRecords; i++)
                {
                    if (i % step != 0) continue;
                    int off = dataStart + i * recSize;
                    if (off + 12 > data.Length) break;

                    float x = BitConverter.ToSingle(data, off);
                    float y = BitConverter.ToSingle(data, off + 4);
                    float z = BitConverter.ToSingle(data, off + 8);

                    // 过滤异常值：正常建筑扫描坐标应在 ±100m (100000mm) 内
                    if (Math.Abs(x) > 100000 || Math.Abs(y) > 100000 || Math.Abs(z) > 100000)
                        continue;
                    // 过滤接近原点的大量无效点（扫描仪原点噪点）
                    if (Math.Abs(x) < 0.01f && Math.Abs(y) < 0.01f && Math.Abs(z) < 0.01f)
                        continue;

                    Vertices.Add(x); Vertices.Add(y); Vertices.Add(z);
                    UpdateBBox(x, y, z);
                    loaded++;
                }

                SimplifiedPointCount = loaded;
                return loaded > 0;
            }
            catch { return false; }
        }

        // ================================================================
        //  STL 解析 — 保持兼容
        // ================================================================
        private bool LoadStl(string filePath, int maxFaces)
        {
            try
            {
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read))
                using (var br = new BinaryReader(fs))
                {
                    byte[] head = br.ReadBytes(5);
                    string headStr = System.Text.Encoding.ASCII.GetString(head).ToLower();
                    fs.Seek(0, SeekOrigin.Begin);

                    if (headStr.StartsWith("solid"))
                        return LoadAsciiStl(fs, maxFaces);
                    else
                        return LoadBinaryStl(br, maxFaces);
                }
            }
            catch { return false; }
        }

        private bool LoadBinaryStl(BinaryReader br, int maxFaces)
        {
            br.ReadBytes(80);
            int faceCount = br.ReadInt32();
            OriginalPointCount = faceCount * 3;
            if (faceCount <= 0 || faceCount > 50000000) return false;

            int step = Math.Max(1, faceCount / maxFaces);
            int loadedFaces = 0;
            _bboxInit = false;

            for (int i = 0; i < faceCount; i++)
            {
                br.ReadBytes(12); // normal
                float v1x = br.ReadSingle(), v1y = br.ReadSingle(), v1z = br.ReadSingle();
                float v2x = br.ReadSingle(), v2y = br.ReadSingle(), v2z = br.ReadSingle();
                float v3x = br.ReadSingle(), v3y = br.ReadSingle(), v3z = br.ReadSingle();
                br.ReadUInt16();

                if (i % step != 0) continue;

                int baseIdx = Vertices.Count / 3;
                Vertices.Add(v1x); Vertices.Add(v1y); Vertices.Add(v1z);
                Vertices.Add(v2x); Vertices.Add(v2y); Vertices.Add(v2z);
                Vertices.Add(v3x); Vertices.Add(v3y); Vertices.Add(v3z);
                Triangles.Add(baseIdx); Triangles.Add(baseIdx + 1); Triangles.Add(baseIdx + 2);
                UpdateBBox(v1x, v1y, v1z);
                UpdateBBox(v2x, v2y, v2z);
                UpdateBBox(v3x, v3y, v3z);
                loadedFaces++;
            }

            SimplifiedPointCount = loadedFaces;
            return true;
        }

        private bool LoadAsciiStl(FileStream fs, int maxFaces)
        {
            var allVerts = new List<float>();
            var allTris = new List<int>();
            int loadedFaces = 0, totalFaces = 0;
            _bboxInit = false;

            using (var sr = new StreamReader(fs, System.Text.Encoding.ASCII, false, 8192, true))
            {
                float v1x = 0, v1y = 0, v1z = 0, v2x = 0, v2y = 0, v2z = 0, v3x = 0, v3y = 0, v3z = 0;
                int vertState = 0, faceInChunk = 0;

                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("facet normal", StringComparison.OrdinalIgnoreCase)) vertState = 1;
                    else if (line.StartsWith("outer loop", StringComparison.OrdinalIgnoreCase)) { vertState = 2; faceInChunk = 0; }
                    else if (line.StartsWith("endfacet", StringComparison.OrdinalIgnoreCase))
                    {
                        totalFaces++;
                        int sample = Math.Max(1, maxFaces > 0 ? totalFaces / maxFaces : 1);
                        if (totalFaces % sample == 0 && faceInChunk >= 3)
                        {
                            int bi = allVerts.Count / 3;
                            allVerts.Add(v1x); allVerts.Add(v1y); allVerts.Add(v1z);
                            allVerts.Add(v2x); allVerts.Add(v2y); allVerts.Add(v2z);
                            allVerts.Add(v3x); allVerts.Add(v3y); allVerts.Add(v3z);
                            allTris.Add(bi); allTris.Add(bi + 1); allTris.Add(bi + 2);
                            loadedFaces++;
                            UpdateBBox(v1x, v1y, v1z);
                            UpdateBBox(v2x, v2y, v2z);
                            UpdateBBox(v3x, v3y, v3z);
                        }
                    }
                    else if (line.StartsWith("vertex ", StringComparison.OrdinalIgnoreCase) && vertState == 2)
                    {
                        var parts = line.Substring(7).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3)
                        {
                            float x = float.Parse(parts[0]), y = float.Parse(parts[1]), z = float.Parse(parts[2]);
                            switch (faceInChunk) { case 0: v1x = x; v1y = y; v1z = z; break; case 1: v2x = x; v2y = y; v2z = z; break; case 2: v3x = x; v3y = y; v3z = z; break; }
                            faceInChunk++;
                        }
                    }
                }
            }

            OriginalPointCount = totalFaces * 3;
            Vertices = allVerts;
            Triangles = allTris;
            SimplifiedPointCount = loadedFaces;
            return loadedFaces > 0;
        }

        private bool _bboxInit;
        private void UpdateBBox(float x, float y, float z)
        {
            if (!_bboxInit) { BBoxMinX = BBoxMaxX = x; BBoxMinY = BBoxMaxY = y; BBoxMinZ = BBoxMaxZ = z; _bboxInit = true; return; }
            if (x < BBoxMinX) BBoxMinX = x; if (x > BBoxMaxX) BBoxMaxX = x;
            if (y < BBoxMinY) BBoxMinY = y; if (y > BBoxMaxY) BBoxMaxY = y;
            if (z < BBoxMinZ) BBoxMinZ = z; if (z > BBoxMaxZ) BBoxMaxZ = z;
        }
    }

}
