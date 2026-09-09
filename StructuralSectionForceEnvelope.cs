using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Axisnetextr
{
    public sealed class StructuralSectionForceControl
    {
        public double Value;
        public int OpenSeesElementId;
        public int IntegrationPoint;
        public int StaticStep;
    }

    public sealed class StructuralIntegrationPointSectionEnvelope
    {
        public int IntegrationPoint;
        public StructuralSectionForceControl MaxAbsNx = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsNy = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsNxy = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsMx = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsMy = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsMxy = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsQx = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsQy = new StructuralSectionForceControl();
    }

    public sealed class StructuralElementSectionForceEnvelope
    {
        public int OpenSeesElementId;
        public string OpenSeesElementType = "";
        public int SegmentIndex;
        public List<StructuralIntegrationPointSectionEnvelope> IntegrationPoints = new List<StructuralIntegrationPointSectionEnvelope>();
    }

    public sealed class StructuralComponentSectionForceEnvelope
    {
        public string SourceElementUid = "";
        public string SourceElementType = "";
        public StructuralSectionForceControl MaxAbsNx = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsNy = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsNxy = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsMx = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsMy = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsMxy = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsQx = new StructuralSectionForceControl();
        public StructuralSectionForceControl MaxAbsQy = new StructuralSectionForceControl();
        public List<StructuralElementSectionForceEnvelope> Elements = new List<StructuralElementSectionForceEnvelope>();
    }

    public sealed class StructuralSectionForceEnvelopePackage
    {
        public string SchemaVersion = "component-section-force-envelope/1.0";
        public string SourceResponse = "OpenSees shell stresses recorder / section force response";
        public string RawOpenSeesComponentOrder = "p11, p22, p1212, m11, m22, m12, q1, q2";
        public string ComponentOrder = "Nx, Ny, Nxy, Mx, My, Mxy, Qx, Qy";
        public string SignConvention = "OpenSees element local section convention; signed controlling values retained";
        public string EngineeringStatus = "section_resultants_ready_for_load_combinations_not_rebar_design";
        public string GateName = "G2_SECTION_RESPONSE";
        public string GateStatus = "passed";
        public string MembraneAndShearUnit = "N/mm";
        public string BendingMomentUnit = "N";
        public string SchemeId = "";
        public string StructuralPayloadSha256 = "";
        public List<StructuralComponentSectionForceEnvelope> Components = new List<StructuralComponentSectionForceEnvelope>();
    }

    /// <summary>
    /// 解析 ShellMITC4/ShellDKGT 的 stresses 响应：每积分点 8 个截面广义力，
    /// 顺序为 Nx, Ny, Nxy, Mx, My, Mxy, Qx, Qy。
    /// </summary>
    public static class StructuralSectionForceEnvelopeBuilder
    {
        public static StructuralSectionForceEnvelopePackage Build(
            string runDirectory,
            IEnumerable<StructuralElementResultMapEntry> mappings)
        {
            if (string.IsNullOrWhiteSpace(runDirectory)) throw new ArgumentNullException("runDirectory");
            if (mappings == null) throw new ArgumentNullException("mappings");
            var mapList = mappings.OrderBy(m => m.SectionResponseFile, StringComparer.Ordinal)
                .ThenBy(m => m.OpenSeesElementId).ToList();
            var components = new Dictionary<string, StructuralComponentSectionForceEnvelope>(StringComparer.Ordinal);

            foreach (var fileGroup in mapList.GroupBy(m => m.SectionResponseFile, StringComparer.Ordinal))
            {
                string path = Path.Combine(runDirectory, fileGroup.Key);
                if (!File.Exists(path)) throw new InvalidDataException("未找到壳截面力文件: " + path);
                string[] rows = File.ReadAllLines(path).Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
                if (rows.Length == 0) throw new InvalidDataException("壳截面力文件为空: " + path);
                var ordered = fileGroup.OrderBy(m => m.OpenSeesElementId).ToList();
                int expectedColumns = ordered.Sum(m => m.IntegrationPointCount * m.SectionComponentsPerPoint);

                var elementLookup = new Dictionary<int, StructuralElementSectionForceEnvelope>();
                foreach (StructuralElementResultMapEntry map in ordered)
                {
                    if (map.IntegrationPointCount <= 0 || map.SectionComponentsPerPoint != 8)
                        throw new InvalidDataException("单元 " + map.OpenSeesElementId + " 的壳截面力契约无效。");
                    StructuralComponentSectionForceEnvelope component;
                    if (!components.TryGetValue(map.SourceElementUid, out component))
                    {
                        component = new StructuralComponentSectionForceEnvelope
                        {
                            SourceElementUid = map.SourceElementUid,
                            SourceElementType = map.SourceElementType
                        };
                        components.Add(map.SourceElementUid, component);
                    }
                    var element = new StructuralElementSectionForceEnvelope
                    {
                        OpenSeesElementId = map.OpenSeesElementId,
                        OpenSeesElementType = map.OpenSeesElementType,
                        SegmentIndex = map.SegmentIndex
                    };
                    for (int gp = 1; gp <= map.IntegrationPointCount; gp++)
                        element.IntegrationPoints.Add(new StructuralIntegrationPointSectionEnvelope { IntegrationPoint = gp });
                    component.Elements.Add(element);
                    elementLookup.Add(map.OpenSeesElementId, element);
                }

                for (int rowIndex = 0; rowIndex < rows.Length; rowIndex++)
                {
                    string[] tokens = rows[rowIndex].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length != expectedColumns)
                        throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                            "{0} 第 {1} 行应有 {2} 列，实际 {3} 列。", fileGroup.Key, rowIndex + 1, expectedColumns, tokens.Length));
                    int offset = 0;
                    foreach (StructuralElementResultMapEntry map in ordered)
                    {
                        StructuralComponentSectionForceEnvelope component = components[map.SourceElementUid];
                        StructuralElementSectionForceEnvelope element = elementLookup[map.OpenSeesElementId];
                        for (int gp = 1; gp <= map.IntegrationPointCount; gp++)
                        {
                            StructuralIntegrationPointSectionEnvelope point = element.IntegrationPoints[gp - 1];
                            double[] values = new double[8];
                            for (int c = 0; c < 8; c++) values[c] = Parse(tokens[offset++], fileGroup.Key);
                            UpdatePair(component.MaxAbsNx, point.MaxAbsNx, values[0], map.OpenSeesElementId, gp, rowIndex + 1);
                            UpdatePair(component.MaxAbsNy, point.MaxAbsNy, values[1], map.OpenSeesElementId, gp, rowIndex + 1);
                            UpdatePair(component.MaxAbsNxy, point.MaxAbsNxy, values[2], map.OpenSeesElementId, gp, rowIndex + 1);
                            UpdatePair(component.MaxAbsMx, point.MaxAbsMx, values[3], map.OpenSeesElementId, gp, rowIndex + 1);
                            UpdatePair(component.MaxAbsMy, point.MaxAbsMy, values[4], map.OpenSeesElementId, gp, rowIndex + 1);
                            UpdatePair(component.MaxAbsMxy, point.MaxAbsMxy, values[5], map.OpenSeesElementId, gp, rowIndex + 1);
                            UpdatePair(component.MaxAbsQx, point.MaxAbsQx, values[6], map.OpenSeesElementId, gp, rowIndex + 1);
                            UpdatePair(component.MaxAbsQy, point.MaxAbsQy, values[7], map.OpenSeesElementId, gp, rowIndex + 1);
                        }
                    }
                }
            }

            var package = new StructuralSectionForceEnvelopePackage();
            package.Components = components.Values.OrderBy(c => c.SourceElementUid, StringComparer.Ordinal).ToList();
            foreach (var component in package.Components) component.Elements = component.Elements.OrderBy(e => e.OpenSeesElementId).ToList();
            return package;
        }

        private static double Parse(string token, string fileName)
        {
            double value;
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidDataException(fileName + " 包含无效或非有限数值: " + token);
            return value;
        }

        private static void UpdatePair(StructuralSectionForceControl component, StructuralSectionForceControl point,
            double value, int elementId, int integrationPoint, int step)
        {
            Update(component, value, elementId, integrationPoint, step);
            Update(point, value, elementId, integrationPoint, step);
        }

        private static void Update(StructuralSectionForceControl control, double value, int elementId, int integrationPoint, int step)
        {
            if (control.OpenSeesElementId != 0 && Math.Abs(value) <= Math.Abs(control.Value)) return;
            control.Value = value;
            control.OpenSeesElementId = elementId;
            control.IntegrationPoint = integrationPoint;
            control.StaticStep = step;
        }
    }
}
