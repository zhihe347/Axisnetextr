using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Axisnetextr
{
    public sealed class StructuralElementResultMapEntry
    {
        public int OpenSeesElementId;
        public string SourceElementUid = "";
        public string SourceElementType = "";
        public string OpenSeesElementType = "";
        public string ResponseFile = "";
        public string SectionResponseFile = "";
        public int NodeCount;
        public int SegmentIndex;
        public int IntegrationPointCount = 4;
        public int SectionComponentsPerPoint = 8;
        public List<int> NodeIds = new List<int>();
        public List<double> NodeCoordinates = new List<double>();
    }

    public sealed class OpenSeesElementResponseExpectation
    {
        public string FileName = "";
        public int ElementCount;
        public int ComponentsPerElement;
    }

    public sealed class StructuralDemandControl
    {
        public double Value;
        public int OpenSeesElementId;
        public int StaticStep;
        public int LocalNode;
    }

    public sealed class StructuralComponentDemandEnvelope
    {
        public string SourceElementUid = "";
        public string SourceElementType = "";
        public List<int> OpenSeesElementIds = new List<int>();
        public StructuralDemandControl MaxAbsFx = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsFy = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsFz = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsMx = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsMy = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsMz = new StructuralDemandControl();
        public StructuralDemandControl MaxForceResultant = new StructuralDemandControl();
        public StructuralDemandControl MaxMomentResultant = new StructuralDemandControl();
        public List<StructuralElementLocalResponseEnvelope> LocalElementResponses = new List<StructuralElementLocalResponseEnvelope>();
    }

    public sealed class StructuralElementLocalResponseEnvelope
    {
        public int OpenSeesElementId;
        public double[] LocalAxisX = new double[3];
        public double[] LocalAxisY = new double[3];
        public double[] LocalAxisZ = new double[3];
        public StructuralDemandControl MaxAbsLocalFx = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsLocalFy = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsLocalFz = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsLocalMx = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsLocalMy = new StructuralDemandControl();
        public StructuralDemandControl MaxAbsLocalMz = new StructuralDemandControl();
    }

    public sealed class StructuralDemandEnvelopePackage
    {
        public string SchemaVersion = "component-demand-envelope/1.1";
        public string ResponseBasis = "OpenSees shell force response; global nodal generalized forces plus auditable element-local transformation";
        public string EngineeringStatus = "response_only_not_rebar_design";
        public string SchemeId = "";
        public string StructuralPayloadSha256 = "";
        public string ForceUnit = "N";
        public string MomentUnit = "N*mm";
        public List<StructuralComponentDemandEnvelope> Components = new List<StructuralComponentDemandEnvelope>();
    }

    /// <summary>
    /// 将 ShellMITC4/ShellDKGT 的 global nodal generalized force 响应聚合回 EasyBIM 构件。
    /// 本层只做可审计响应包络，不将节点广义力误称为壳截面内力或正式配筋需求。
    /// </summary>
    public static class StructuralDemandEnvelopeBuilder
    {
        public static StructuralDemandEnvelopePackage Build(
            string runDirectory,
            IEnumerable<StructuralElementResultMapEntry> mappings)
        {
            if (string.IsNullOrWhiteSpace(runDirectory)) throw new ArgumentNullException("runDirectory");
            if (mappings == null) throw new ArgumentNullException("mappings");

            var mapList = mappings.OrderBy(m => m.ResponseFile, StringComparer.Ordinal)
                .ThenBy(m => m.OpenSeesElementId).ToList();
            var byUid = new Dictionary<string, StructuralComponentDemandEnvelope>(StringComparer.Ordinal);

            foreach (var fileGroup in mapList.GroupBy(m => m.ResponseFile, StringComparer.Ordinal))
            {
                string path = Path.Combine(runDirectory, fileGroup.Key);
                if (!File.Exists(path)) throw new InvalidDataException("未找到壳单元响应文件: " + path);
                string[] rows = File.ReadAllLines(path).Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
                if (rows.Length == 0) throw new InvalidDataException("壳单元响应文件为空: " + path);

                var ordered = fileGroup.OrderBy(m => m.OpenSeesElementId).ToList();
                int expectedColumns = ordered.Sum(m => m.NodeCount * 6);
                for (int rowIndex = 0; rowIndex < rows.Length; rowIndex++)
                {
                    string[] tokens = rows[rowIndex].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length != expectedColumns)
                        throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                            "{0} 第 {1} 行应有 {2} 列，实际 {3} 列。",
                            fileGroup.Key, rowIndex + 1, expectedColumns, tokens.Length));

                    int offset = 0;
                    foreach (StructuralElementResultMapEntry map in ordered)
                    {
                        StructuralComponentDemandEnvelope envelope;
                        if (!byUid.TryGetValue(map.SourceElementUid, out envelope))
                        {
                            envelope = new StructuralComponentDemandEnvelope
                            {
                                SourceElementUid = map.SourceElementUid,
                                SourceElementType = map.SourceElementType
                            };
                            byUid.Add(map.SourceElementUid, envelope);
                        }
                        if (!envelope.OpenSeesElementIds.Contains(map.OpenSeesElementId))
                            envelope.OpenSeesElementIds.Add(map.OpenSeesElementId);
                        StructuralElementLocalResponseEnvelope local = envelope.LocalElementResponses
                            .FirstOrDefault(item => item.OpenSeesElementId == map.OpenSeesElementId);
                        if (local == null)
                        {
                            local = CreateLocalEnvelope(map);
                            envelope.LocalElementResponses.Add(local);
                        }

                        for (int localNode = 1; localNode <= map.NodeCount; localNode++)
                        {
                            double fx = Parse(tokens[offset++], fileGroup.Key);
                            double fy = Parse(tokens[offset++], fileGroup.Key);
                            double fz = Parse(tokens[offset++], fileGroup.Key);
                            double mx = Parse(tokens[offset++], fileGroup.Key);
                            double my = Parse(tokens[offset++], fileGroup.Key);
                            double mz = Parse(tokens[offset++], fileGroup.Key);
                            Update(envelope.MaxAbsFx, fx, map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(envelope.MaxAbsFy, fy, map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(envelope.MaxAbsFz, fz, map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(envelope.MaxAbsMx, mx, map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(envelope.MaxAbsMy, my, map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(envelope.MaxAbsMz, mz, map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(envelope.MaxForceResultant, Math.Sqrt(fx * fx + fy * fy + fz * fz), map.OpenSeesElementId, rowIndex + 1, localNode, false);
                            Update(envelope.MaxMomentResultant, Math.Sqrt(mx * mx + my * my + mz * mz), map.OpenSeesElementId, rowIndex + 1, localNode, false);
                            Update(local.MaxAbsLocalFx, Dot(fx, fy, fz, local.LocalAxisX), map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(local.MaxAbsLocalFy, Dot(fx, fy, fz, local.LocalAxisY), map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(local.MaxAbsLocalFz, Dot(fx, fy, fz, local.LocalAxisZ), map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(local.MaxAbsLocalMx, Dot(mx, my, mz, local.LocalAxisX), map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(local.MaxAbsLocalMy, Dot(mx, my, mz, local.LocalAxisY), map.OpenSeesElementId, rowIndex + 1, localNode, true);
                            Update(local.MaxAbsLocalMz, Dot(mx, my, mz, local.LocalAxisZ), map.OpenSeesElementId, rowIndex + 1, localNode, true);
                        }
                    }
                }
            }

            var package = new StructuralDemandEnvelopePackage();
            package.Components = byUid.Values.OrderBy(v => v.SourceElementUid, StringComparer.Ordinal).ToList();
            foreach (var component in package.Components)
            {
                component.OpenSeesElementIds.Sort();
                component.LocalElementResponses = component.LocalElementResponses.OrderBy(e => e.OpenSeesElementId).ToList();
            }
            return package;
        }

        private static StructuralElementLocalResponseEnvelope CreateLocalEnvelope(StructuralElementResultMapEntry map)
        {
            if (map.NodeCoordinates == null || map.NodeCoordinates.Count != map.NodeCount * 3 || map.NodeCount < 3)
                throw new InvalidDataException("单元 " + map.OpenSeesElementId + " 缺少完整节点坐标，无法建立局部坐标系。");
            double[] p1 = Point(map.NodeCoordinates, 0);
            double[] p2 = Point(map.NodeCoordinates, 1);
            double[] p3 = Point(map.NodeCoordinates, map.NodeCount == 4 ? 3 : 2);
            double[] ex = Normalize(Subtract(p2, p1), map.OpenSeesElementId);
            double[] ez = Normalize(Cross(ex, Subtract(p3, p1)), map.OpenSeesElementId);
            double[] ey = Normalize(Cross(ez, ex), map.OpenSeesElementId);
            return new StructuralElementLocalResponseEnvelope
            {
                OpenSeesElementId = map.OpenSeesElementId,
                LocalAxisX = ex,
                LocalAxisY = ey,
                LocalAxisZ = ez
            };
        }

        private static double[] Point(IList<double> coordinates, int index)
        {
            int offset = index * 3;
            return new[] { coordinates[offset], coordinates[offset + 1], coordinates[offset + 2] };
        }

        private static double[] Subtract(double[] a, double[] b)
        {
            return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        }

        private static double[] Cross(double[] a, double[] b)
        {
            return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }

        private static double[] Normalize(double[] vector, int elementId)
        {
            double length = Math.Sqrt(Dot(vector[0], vector[1], vector[2], vector));
            if (length <= 1.0e-9) throw new InvalidDataException("单元 " + elementId + " 的局部坐标轴退化。");
            return new[] { vector[0] / length, vector[1] / length, vector[2] / length };
        }

        private static double Dot(double x, double y, double z, double[] axis)
        {
            return x * axis[0] + y * axis[1] + z * axis[2];
        }

        private static double Parse(string token, string fileName)
        {
            double value;
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidDataException(fileName + " 包含无效或非有限数值: " + token);
            return value;
        }

        private static void Update(StructuralDemandControl control, double value, int elementId, int step, int localNode, bool compareAbsolute)
        {
            double candidate = compareAbsolute ? Math.Abs(value) : value;
            double current = compareAbsolute ? Math.Abs(control.Value) : control.Value;
            if (control.OpenSeesElementId != 0 && candidate <= current) return;
            control.Value = value;
            control.OpenSeesElementId = elementId;
            control.StaticStep = step;
            control.LocalNode = localNode;
        }
    }
}
