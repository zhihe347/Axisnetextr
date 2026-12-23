using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    // Persistence and engineering status are independent from the CAD/WPF host.
    public sealed class RebarModelSnapshot
    {
        public string Fingerprint { get; set; }
        public List<RebarMember> Members { get; set; } = new List<RebarMember>();
        public List<RebarConnection> Connections { get; set; } = new List<RebarConnection>();
    }
    public sealed class RebarMember
    {
        public List<double[]> SurfaceTriangles { get; set; } = new List<double[]>();
        public bool? IsExterior { get; set; }
        public string DetailParameters { get; set; }
        public List<double[]> Openings { get; set; } = new List<double[]>();
        public string Uid { get; set; }
        public string Name { get; set; }
        public string Floor { get; set; }
        public string FloorId { get; set; }
        public string Kind { get; set; }
        public string Material { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Thickness { get; set; }
        public double[] Geometry { get; set; } = new double[0];
        public List<RebarGroup> ExistingGroups { get; set; } = new List<RebarGroup>();
        internal RebarMember CopyForDrawing()
        {
            var copy = (RebarMember)MemberwiseClone();
            copy.Geometry = (double[])Geometry?.Clone();
            copy.ExistingGroups = RebarWorkflow.Clone(ExistingGroups);
            copy.Openings = RebarProject.CopyCoordinates(Openings);
            copy.SurfaceTriangles = RebarProject.CopyCoordinates(SurfaceTriangles);
            return copy;
        }

        [JsonIgnore] public string KindLabel { get { return Kind == "wall" ? "墙板" : "楼板"; } }
        [JsonIgnore] public string Dimensions { get { return string.Format(CultureInfo.InvariantCulture, Kind=="wall"?"宽 {0:0.###} × 高 {1:0.###} × 厚 {2:0.###}":"{0:0.###} × {1:0.###} × 厚 {2:0.###}", Width, Height, Thickness); } }
    }
    public sealed class RebarConnection
    {
        public List<double[]> SurfaceTriangles { get; set; } = new List<double[]>();
        public string Number { get; set; }
        public List<double[]> GrooveTriangles { get; set; } = new List<double[]>();
        public string FloorId { get; set; }
        public double[] Geometry { get; set; } = new double[0];
        public string Uid { get; set; }
        public string Floor { get; set; }
        public string Type { get; set; }
        public string Parameters { get; set; }

        internal RebarConnection CopyForDrawing()
        {
            var copy = (RebarConnection)MemberwiseClone();
            copy.Geometry = (double[])Geometry?.Clone();
            copy.SurfaceTriangles = RebarProject.CopyCoordinates(SurfaceTriangles);
            copy.GrooveTriangles = RebarProject.CopyCoordinates(GrooveTriangles);
            return copy;
        }
    }
    public sealed class RebarGroup
    {
        public string Face { get; set; }
        public string Direction { get; set; }
        public double? Diameter { get; set; }
        public double? Spacing { get; set; }
        public double? CentreDepth { get; set; }
        public bool Locked { get; set; }
        [JsonIgnore] public double? AreaPerMetre
        {
            get { return Diameter.HasValue && Spacing.HasValue && RebarWorkflow.Positive(Diameter.Value) && RebarWorkflow.Positive(Spacing.Value)
                ? (double?)(Math.PI * Diameter.Value * Diameter.Value * 250 / Spacing.Value) : null; }
        }
    }
    public sealed class RebarDraft
    {
        public string MemberUid { get; set; }
        public string ModelFingerprint { get; set; }
        public string Note { get; set; } = "";
        public double? Cover { get; set; }
        public string SteelGrade { get; set; } = "";
        public List<RebarGroup> Groups { get; set; } = new List<RebarGroup>();
        public string UpdatedUtc { get; set; }
    }
    public sealed class RebarForceValue
    {
        public string Combination { get; set; }
        public string LimitState { get; set; }
        public string Section { get; set; }
        public string Component { get; set; }
        public double Value { get; set; }
        public string Unit { get; set; }
    }
    public sealed class RebarForceMember
    {
        public string EasyBimUidReference { get; set; }
        public string Uid { get; set; }
        public string Kind { get; set; }
        public string FaceDefinition { get; set; }
        public double[] LocalX { get; set; }
        public double[] LocalY { get; set; }
        public double[] LocalZ { get; set; }
        public List<RebarForceValue> Values { get; set; } = new List<RebarForceValue>();
    }
    public sealed class RebarMemberMap
    {
        public string ExternalId { get; set; }
        public string ModelUid { get; set; }
    }
    public sealed class RebarResultBatch
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FileName { get; set; }
        public string FileSha256 { get; set; }
        public string ImportedUtc { get; set; }
        // This is the model observed during import, NOT proof of the analysis source model.
        public string ObservedModelFingerprint { get; set; }
        public string SourceSchema { get; set; }
        public string SourceSoftware { get; set; }
        public string SourceModelId { get; set; }
        public string SourceRevision { get; set; }
        public string SignConvention { get; set; }
        public string MappingFingerprint { get; set; }
        public List<RebarMemberMap> Mappings { get; set; } = new List<RebarMemberMap>();
        public List<RebarForceMember> Members { get; set; } = new List<RebarForceMember>();
        [JsonIgnore] public string Label { get { return ImportedUtc + " · " + FileName; } }
    }
    public sealed class RebarSheet
    {
        public string Number { get; set; }
        public string Kind { get; set; }
        public string TargetUid { get; set; }
        public string Title { get; set; }
        public string ModelFingerprint { get; set; }
        public string DraftFingerprint { get; set; }
        public string Note { get; set; } = "";
    }
    public sealed class RebarProject
    {
        public string GlobalSteelGrade {get;set;}="";
        public Dictionary<string,string> DrawingTypeNumbers {get;set;}=new Dictionary<string,string>();
        public double? WallCover {get;set;}
        public double? SlabCover {get;set;}
        public string WallOuterDirection {get;set;}="";
        public string SlabTopOuterDirection {get;set;}="";
        public string SlabBottomOuterDirection {get;set;}="";
        public double RebarLayerGap {get;set;}=0;
        public List<RebarDrawingRun> DrawingRuns { get; set; } = new List<RebarDrawingRun>();
        public Dictionary<string, string> DisplayNumbers { get; set; } = new Dictionary<string, string>();
        public string SchemaVersion { get; set; } = "easybim-rebar-workspace/1.0";
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "墙板、楼板配筋方案";
        public string DesignNotes { get; set; } = "";
        public int Revision { get; set; } = 1;
        public RebarModelSnapshot Model { get; set; } = new RebarModelSnapshot();
        public List<RebarResultBatch> Batches { get; set; } = new List<RebarResultBatch>();
        public string SelectedBatchId { get; set; }
        public List<RebarDraft> Drafts { get; set; } = new List<RebarDraft>();
        public List<RebarSheet> Sheets { get; set; } = new List<RebarSheet>();
        public int NextSheetNumber { get; set; } = 1;
        public List<string> History { get; set; } = new List<string>();

        internal static List<double[]> CopyCoordinates(List<double[]> rows)
        {
            if (rows == null) return null;
            var copy = new List<double[]>(rows.Count);
            foreach (var row in rows) copy.Add((double[])row?.Clone());
            return copy;
        }

        // 模型坐标直接深拷贝，避免把数百万个浮点数先序列化再读回。其余工程数据沿用原拷贝规则。
        internal RebarProject CopyForDrawing()
        {
            var settings = (RebarProject)MemberwiseClone();
            settings.Model = null;
            var copy = RebarWorkflow.Clone(settings);
            copy.Model = new RebarModelSnapshot
            {
                Fingerprint = Model.Fingerprint,
                Members = Model.Members.Select(m => m.CopyForDrawing()).ToList(),
                Connections = Model.Connections.Select(c => c.CopyForDrawing()).ToList()
            };
            return copy;
        }
    }
    public sealed class RebarIssue
    {
        public string Target { get; set; }
        public string Stage { get; set; }
        public string Message { get; set; }
    }
    public sealed class RebarRuleSource
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public string Role { get; set; }
        public string State { get; set; }
    }
    public static partial class RebarWorkflow
    {
        public const string InputMessage = "外部设计内力按组合与截面位置保留同组带符号分量；数据接入不代表配筋验算通过。";
        public static readonly string[] ForceNames = { "Nx", "Ny", "Nxy", "Mx", "My", "Mxy", "Qx", "Qy" };
        public static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }
        public static bool Positive(double n) { return Finite(n) && n > 0; }
        public static string Hash(string value)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? ""))).Replace("-", "").ToLowerInvariant(); }
        public static T Clone<T>(T value)
        { return JsonConvert.DeserializeObject<T>(JsonConvert.SerializeObject(value), Settings()); }
        private static JsonSerializerSettings Settings()
        { return new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None, MaxDepth = 64, DateParseHandling = DateParseHandling.None }; }
        public static RebarResultBatch SelectedBatch(RebarProject p)
        { return p.Batches.FirstOrDefault(b => b.Id == p.SelectedBatchId); }
        public static void Changed(RebarProject p, string message)
        { p.Revision++; p.History.Add(DateTime.UtcNow.ToString("o") + " " + message); }
        public static void Refresh(RebarProject p, RebarModelSnapshot model)
        {
            ValidateModel(model);
            if (p.Model.Fingerprint == model.Fingerprint) return;
            p.Model = Clone(model);
            EnsureDisplayNumbers(p);
            Changed(p, "模型快照更新；旧结果、草案及图纸目录保留，按版本重新核对。");
        }
        private static void ValidateModel(RebarModelSnapshot model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.Fingerprint) || model.Members == null || model.Connections == null)
                throw new InvalidDataException("模型快照缺失。");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in model.Members)
            {
                if (m == null || string.IsNullOrWhiteSpace(m.Uid) || !ids.Add(m.Uid) || (m.Kind != "wall" && m.Kind != "slab")
                    || !Positive(m.Width) || !Positive(m.Height) || !Positive(m.Thickness) || m.Geometry == null || m.Geometry.Any(x => !Finite(x)))
                    throw new InvalidDataException("模型构件身份、类型或尺寸无效。");
            }
            foreach (var c in model.Connections)
                if (c == null || string.IsNullOrWhiteSpace(c.Uid) || !ids.Add(c.Uid)) throw new InvalidDataException("连接身份缺失或重复。");
        }
        private static string RequiredString(JToken root, string field)
        {
            var token = root[field];
            if (token == null || token.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)token))
                throw new InvalidDataException("结果包缺少文本字段：" + field);
            return (string)token;
        }
        private static double RequiredNumber(JToken root, string field)
        {
            var token = root[field]; double value;
            if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                || !double.TryParse(token.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !Finite(value))
                throw new InvalidDataException("结果包缺少有限数值：" + field);
            return value;
        }
        private static double[] ReadAxis(JToken root, string field)
        {
            var a = root[field] as JArray;
            if (a == null || a.Count != 3) throw new InvalidDataException("局部坐标轴缺少三个分量：" + field);
            var v = a.Select(t => { double n; if ((t.Type != JTokenType.Float && t.Type != JTokenType.Integer) || !double.TryParse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n) || !Finite(n)) throw new InvalidDataException("局部坐标轴无效：" + field); return n; }).ToArray();
            if (Math.Abs(v.Sum(x => x*x) - 1) > 0.00001) throw new InvalidDataException("局部坐标轴必须为单位向量：" + field);
            return v;
        }
        public static RebarResultBatch ParseExternalForces(string json, string fileName, string observedModel)
        {
            if (json == null || json.Length > 32 * 1024 * 1024) throw new InvalidDataException("结果包为空或超过 32 MB，请按批次拆分。");
            JObject root;
            using (var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 64, DateParseHandling = DateParseHandling.None })
                root = JObject.Load(reader);
            if (RequiredString(root, "SchemaVersion") != "easybim-external-forces/1.0")
                throw new InvalidDataException("请选择外部内力标准数据包 easybim-external-forces/1.0，可先导出填写模板。");
            if (RequiredString(root, "ForceBasis") != "shell-resultants-per-unit-width")
                throw new InvalidDataException("本版接入单位宽度板壳截面内力。整体截面 N/V/M 或节点力不能按本契约导入。");
            if (RequiredString(root, "ResultKind") != "concurrent-design-combinations")
                throw new InvalidDataException("需要同一组合、同一截面的同时内力，不能把各分量独立包络值拼接。");
            string membrane = RequiredString(root, "MembraneAndShearUnit"), moment = RequiredString(root, "BendingMomentUnit");
            if ((membrane != "N/mm" && membrane != "kN/m") || (moment != "N" && moment != "kN*m/m"))
                throw new InvalidDataException("单位须明确为 N/mm 或 kN/m，以及 N 或 kN*m/m。禁止猜测换算。");
            var components = root["Components"] as JArray;
            if (components == null || components.Count == 0) throw new InvalidDataException("结果包没有构件截面内力。");
            var batch = new RebarResultBatch { FileName = Path.GetFileName(fileName), FileSha256 = Hash(json), ImportedUtc = DateTime.UtcNow.ToString("o"),
                ObservedModelFingerprint = observedModel, SourceSchema = (string)root["SchemaVersion"],
                SourceSoftware = RequiredString(root, "SourceSoftware"), SourceModelId = RequiredString(root, "SourceModelId"),
                SourceRevision = RequiredString(root, "SourceRevision"), SignConvention = RequiredString(root, "SignConvention") };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in components)
            {
                if (!(row is JObject)) throw new InvalidDataException("构件内力项格式错误。");
                var m = new RebarForceMember { Uid = RequiredString(row, "ExternalId"), Kind = RequiredString(row, "Kind"), FaceDefinition = RequiredString(row, "FaceDefinition"),
                    LocalX = ReadAxis(row, "LocalX"), LocalY = ReadAxis(row, "LocalY"), LocalZ = ReadAxis(row, "LocalZ") };
                m.EasyBimUidReference = row["EasyBimUidReference"]?.Type == JTokenType.String ? (string)row["EasyBimUidReference"] : null;
                if (!seen.Add(m.Uid)) throw new InvalidDataException("结果中构件 UID 重复：" + m.Uid);
                if (m.Kind != "wall" && m.Kind != "slab") throw new InvalidDataException("不支持的构件类型：" + m.Kind);
                ValidateAxes(m);
                var cases = row["Cases"] as JArray;
                if (cases == null || cases.Count == 0) throw new InvalidDataException(m.Uid + " 缺少设计组合与截面记录。");
                var caseKeys = new HashSet<string>();
                foreach (var c in cases)
                {
                    string combination = RequiredString(c, "CombinationId"), section = RequiredString(c, "SectionId"), limit = RequiredString(c, "LimitState");
                    if (!new[] { "ULS", "SLS-characteristic", "SLS-frequent", "SLS-quasi-permanent" }.Contains(limit)) throw new InvalidDataException("极限状态标识不受支持：" + limit);
                    if (!caseKeys.Add(JsonConvert.SerializeObject(new[] { combination, section, limit }))) throw new InvalidDataException(m.Uid + " 的组合/截面重复。");
                    var v = c["Values"] as JObject;
                    if (v == null) throw new InvalidDataException(m.Uid + " 缺少同时内力 Values。");
                    foreach (string name in ForceNames)
                    {
                        double value = RequiredNumber(v, name) * (name.StartsWith("M") && moment == "kN*m/m" ? 1000 : 1);
                        if (!Finite(value)) throw new InvalidDataException("内力换算溢出：" + name);
                        m.Values.Add(new RebarForceValue { Component = name, Value = value, Unit = name.StartsWith("M") ? "N" : "N/mm",
                            Combination = combination, LimitState = limit, Section = section });
                    }
                }
                batch.Members.Add(m);
            }
            return batch;
        }
        public static void Import(RebarProject p, RebarResultBatch batch)
        {
            var previous = p.Batches.FirstOrDefault(b => b.FileSha256 == batch.FileSha256);
            if (previous != null)
            {
                p.SelectedBatchId = previous.Id;
                // Re-importing an old file MUST NOT make stale results current.
                return;
            }
            p.Batches.Add(batch); p.SelectedBatchId = batch.Id;
            Changed(p, "接入外部内力批次：" + batch.FileName + "；构件对应待确认，未执行配筋设计。");
        }
        private static void ValidateAxes(RebarForceMember m)
        {
            var x=m.LocalX; var y=m.LocalY; var z=m.LocalZ;
            if (new[] {x,y,z}.Any(a => a==null || a.Length!=3 || a.Any(n=>!Finite(n)) || Math.Abs(a.Sum(n=>n*n)-1)>0.00001)) throw new InvalidDataException("局部轴不是单位向量。");
            if (Math.Abs(x.Zip(y,(a,b)=>a*b).Sum())>0.00001 || Math.Abs(x.Zip(z,(a,b)=>a*b).Sum())>0.00001 || Math.Abs(y.Zip(z,(a,b)=>a*b).Sum())>0.00001
                || (x[1]*y[2]-x[2]*y[1])*z[0]+(x[2]*y[0]-x[0]*y[2])*z[1]+(x[0]*y[1]-x[1]*y[0])*z[2] < 0.99999)
                throw new InvalidDataException("局部坐标轴须正交且为右手系。");
        }
        public static void SetMappings(RebarProject p, IEnumerable<RebarMemberMap> mappings)
        {
            var b=SelectedBatch(p); if(b==null)throw new InvalidOperationException("请先导入外部内力。");
            if(b.ObservedModelFingerprint!=p.Model.Fingerprint)throw new InvalidOperationException("模型已改变，不能通过重新映射将旧数据变为当前结果。请取得对应修订版的外部结果。");
            var map=mappings.Where(m=>!string.IsNullOrWhiteSpace(m.ModelUid)).ToList();
            if(map.Select(m=>m.ExternalId).Distinct().Count()!=map.Count || map.Select(m=>m.ModelUid).Distinct().Count()!=map.Count)throw new InvalidOperationException("构件对应必须一对一；拆分/合并须由数据提供方重新整理内力。");
            foreach(var m in map)
            {
                var source=b.Members.SingleOrDefault(x=>x.Uid==m.ExternalId); var target=p.Model.Members.SingleOrDefault(x=>x.Uid==m.ModelUid);
                if(source==null || target==null || source.Kind!=target.Kind)throw new InvalidOperationException("构件编号不存在或墙板/楼板类型不符。");
            }
            b.Mappings=Clone(map); b.MappingFingerprint=p.Model.Fingerprint; Changed(p,"保存外部构件与模型对应："+map.Count+" 项（不代表结构校核通过）。");
        }
        public static RebarForceMember ForceMember(RebarProject p, string uid)
        {
            var b=SelectedBatch(p); if(b==null)return null;
            var m=b.Mappings.FirstOrDefault(x=>x.ModelUid==uid);
            return m==null?null:b.Members.FirstOrDefault(x=>x.Uid==m.ExternalId);
        }
        public static string ResultState(RebarProject p, RebarMember member)
        {
            var b = SelectedBatch(p);
            if (b == null) return "未接入";
            if (b.ObservedModelFingerprint != p.Model.Fingerprint) return "模型已变更 · 结果待更新";
            var m = ForceMember(p, member.Uid);
            if (m == null) return "待建立构件对应";
            if (m.Kind != member.Kind) return "构件类型不符";
            return "已关联外部内力 · 待设计";
        }
        public static RebarDraft EditDraft(RebarProject p, RebarMember m)
        {
            var existing = p.Drafts.FirstOrDefault(d => d.MemberUid == m.Uid);
            return existing == null ? new RebarDraft { MemberUid = m.Uid, ModelFingerprint = p.Model.Fingerprint, Groups = Clone(m.ExistingGroups),SteelGrade=p.GlobalSteelGrade,Cover=m.Kind=="wall"?p.WallCover:p.SlabCover } : Clone(existing);
        }
        public static void ValidateDraft(RebarDraft draft)
        {
            if (draft == null || string.IsNullOrWhiteSpace(draft.MemberUid) || draft.Groups == null || draft.Groups.Count != 4)
                throw new InvalidDataException("墙板、楼板草案应包含两面、两个方向共四组分布筋。");
            if (draft.Groups.Any(g => g == null || string.IsNullOrWhiteSpace(g.Face) || string.IsNullOrWhiteSpace(g.Direction))
                || draft.Groups.Select(g => g.Face + ":" + g.Direction).Distinct().Count() != 4)
                throw new InvalidDataException("钢筋面层或方向缺失/重复。");
            if (draft.Cover.HasValue && !Positive(draft.Cover.Value)) throw new InvalidDataException("保护层须为正的有限值。");
            foreach (var g in draft.Groups)
            {
                if(g.CentreDepth.HasValue && (!Positive(g.CentreDepth.Value) || (draft.Cover.HasValue && g.Diameter.HasValue && g.CentreDepth.Value < draft.Cover.Value+g.Diameter.Value/2)))
                    throw new InvalidDataException(g.Face+" / "+g.Direction+"：钢筋中心距本面须满足保护层要求。");
                if (!g.Diameter.HasValue || !g.Spacing.HasValue || !Positive(g.Diameter.Value) || !Positive(g.Spacing.Value)
                    || g.Diameter > 100 || g.Spacing > 10000 || g.Spacing <= g.Diameter || !g.AreaPerMetre.HasValue || !Finite(g.AreaPerMetre.Value))
                    throw new InvalidDataException(g.Face + " / " + g.Direction + "：直径/间距输入无效，间距应大于直径。此检查仅为输入检查。");
            }
        }
        public static void SaveDraft(RebarProject p, RebarDraft draft)
        {
            var depthMember=p.Model.Members.SingleOrDefault(m=>m.Uid==draft.MemberUid);
            if(depthMember!=null)ResolveLayerDepths(p,depthMember,draft);
            ValidateDraft(draft);
            var member = p.Model.Members.SingleOrDefault(x => x.Uid == draft.MemberUid);
            if (member == null) throw new InvalidOperationException("构件已不存在。");
            if(!string.IsNullOrWhiteSpace(p.GlobalSteelGrade)&&draft.SteelGrade!=p.GlobalSteelGrade)throw new InvalidOperationException("钢筋等级与全局设置不一致，请刷新草案。");
            var globalCover=member.Kind=="wall"?p.WallCover:p.SlabCover;
            if(globalCover.HasValue&&draft.Cover!=globalCover)throw new InvalidOperationException("保护层与该类构件全局设置不一致，请刷新草案。");
            if (draft.ModelFingerprint != p.Model.Fingerprint) throw new InvalidOperationException("草案所依据模型已改变，请核对并重新建立草案。");
            var expected = member.ExistingGroups.Select(g => g.Face + ":" + g.Direction).OrderBy(x => x);
            if (!expected.SequenceEqual(draft.Groups.Select(g => g.Face + ":" + g.Direction).OrderBy(x => x)))
                throw new InvalidOperationException("面层与方向不匹配当前构件。");
            if (draft.Cover.HasValue && 2 * draft.Cover.Value >= member.Thickness)
                throw new InvalidOperationException("双面保护层已占满板厚，请核对。");
            var old = p.Drafts.FirstOrDefault(x => x.MemberUid == draft.MemberUid);
            if (old != null) foreach (var group in old.Groups.Where(g => g.Locked))
            {
                var next = draft.Groups.Single(g => g.Face == group.Face && g.Direction == group.Direction);
                if (next.Locked && (next.Diameter != group.Diameter || next.Spacing != group.Spacing))
                    throw new InvalidOperationException("请先解除 " + group.Face + group.Direction + " 的锁定，再修改参数。");
            }
            var copy = Clone(draft); copy.UpdatedUtc = DateTime.UtcNow.ToString("o");
            if (old != null) p.Drafts.Remove(old);
            p.Drafts.Add(copy); Changed(p, "保存构件配筋草案：" + member.Name + "（未完成规范验算，未写入承力模型）。");
        }
        public static string DraftStamp(RebarProject p, string uid)
        { var d = p.Drafts.FirstOrDefault(x => x.MemberUid == uid); return d == null ? "" : Hash(JsonConvert.SerializeObject(d)); }
        public static string SheetState(RebarProject p, RebarSheet sheet)
        { return SheetState(p, sheet, Hash(JsonConvert.SerializeObject(p.Drafts))); }
        internal static string SheetState(RebarProject p, RebarSheet sheet, string currentDraftFingerprint)
        {
            bool exists = sheet.Kind == "结构布置图" ? p.Model.Members.Any(m => m.FloorId == sheet.TargetUid)
                : sheet.Kind == "构件配筋三视图" ? p.Model.Members.Any(m => m.Uid == sheet.TargetUid)
                : p.Model.Connections.Any(c => c.Uid == sheet.TargetUid);
            if (!exists) return "对象已删除 · 历史目录";
            if (sheet.ModelFingerprint != p.Model.Fingerprint || sheet.DraftFingerprint != DraftStamp(p, sheet.TargetUid)) return "待更新";
            var member=p.Model.Members.FirstOrDefault(m=>m.Uid==sheet.TargetUid);
            var connection=p.Model.Connections.FirstOrDefault(c=>c.Uid==sheet.TargetUid);
            string floor=sheet.Kind=="结构布置图"?sheet.TargetUid:member?.FloorId??connection?.FloorId;
            if(string.IsNullOrEmpty(floor) && connection!=null)
                floor=p.Model.Members.FirstOrDefault(m=>m.Floor==connection.Floor)?.FloorId;
            bool node=sheet.Kind=="节点大样图";
            bool plan=sheet.Kind=="结构布置图";
            var run=p.DrawingRuns?.LastOrDefault(r=>plan
                ? (r.PlanFloorIds??r.FloorIds)?.Contains(floor)==true
                : r.FloorIds?.Contains(floor)==true ||
                    (node?r.NodeCodes:r.DetailCodes)?.ContainsKey(sheet.TargetUid)==true);
            if(run==null)return node && connection?.SurfaceTriangles?.Count>0 ? "待生成剖面" :
                node?"待补节点实体":"待出图";
            if(run.ModelFingerprint!=p.Model.Fingerprint || run.DraftFingerprint!=currentDraftFingerprint)return "待更新";
            if(node)
                return run.NodeCodes!=null && run.NodeCodes.TryGetValue(sheet.TargetUid,out string nodeCode)
                    ? nodeCode+" · 剖面待核" : "待补剖切实体";
            if(sheet.Kind=="结构布置图")return "平面已生成";
            if(run.DetailCodes==null)return "旧版记录待核";
            return run.DetailCodes.TryGetValue(sheet.TargetUid,out string code) ? code+" · 详图待核" : "待出图";
        }
        public static void BuildSheetIndex(RebarProject p)
        {
            EnsureDisplayNumbers(p);
            foreach (var floor in p.Model.Members.GroupBy(x => x.FloorId)) AddSheet(p, "结构布置图", floor.Key, floor.First().Floor + " · 结构布置");
            foreach (var m in p.Model.Members) AddSheet(p, "构件配筋三视图", m.Uid, m.Name + " · 配筋三视图");
            foreach (var c in p.Model.Connections)
            {
                AddSheet(p, "节点大样图", c.Uid, c.Number + " · " + c.Type + " · 节点大样");
                AddSheet(p, "钢板尺寸图", c.Uid, c.Number + " · " + c.Type + " · 钢板尺寸");
            }
            Changed(p, "更新图纸目录，保留既有图号。");
        }
        private static void AddSheet(RebarProject p, string kind, string uid, string title)
        {
            var sheet = p.Sheets.SingleOrDefault(s => s.Kind == kind && s.TargetUid == uid);
            if (sheet == null)
            {
                sheet = new RebarSheet { Kind = kind, TargetUid = uid, Number = "R-" + (p.NextSheetNumber++).ToString("D4", CultureInfo.InvariantCulture) };
                p.Sheets.Add(sheet);
            }
            sheet.Title = title; sheet.ModelFingerprint = p.Model.Fingerprint; sheet.DraftFingerprint = DraftStamp(p, uid);
        }
        public static List<RebarIssue> Issues(RebarProject p)
        {
            var list = new List<RebarIssue>();
            Action<string, string, string> add = (t, s, m) => list.Add(new RebarIssue { Target = t, Stage = s, Message = m });
            if (p.Model.Members.Count == 0) add("项目", "模型", "当前文档没有墙板、楼板。");
            var batch = SelectedBatch(p);
            if (batch == null) add("项目", "内力接入", "尚未接入外部设计内力。请先导出模板并交由计算数据提供方填写。");
            else
            {
                add("项目", "设计条件", InputMessage);
                add("项目", "结果来源", "外部模型、组合完整性、坐标/正负面与本模型的关系仍需设计核对。");
                if (batch.ObservedModelFingerprint != p.Model.Fingerprint) add("项目", "版本", "模型/连接已变化，当前整批结果待更新。");
                foreach (var f in batch.Members.Where(f => !batch.Mappings.Any(m => m.ExternalId == f.Uid))) add(f.Uid, "构件匹配", "外部构件尚未关联本模型。");
                foreach (var m in p.Model.Members.Where(m => ForceMember(p,m.Uid)==null)) add(m.Name, "构件匹配", "缺少对应内力。");
                foreach(var f in batch.Members)
                { if(!f.Values.Any(v=>v.LimitState=="ULS"))add(f.Uid,"内力范围","缺少承载能力极限状态组合。");
                  if(!f.Values.Any(v=>v.LimitState.StartsWith("SLS-")))add(f.Uid,"内力范围","缺少正常使用极限状态组合，无法支持相应裂缝/变形复核。"); }
            }
            foreach (var d in p.Drafts.Where(d => d.ModelFingerprint != p.Model.Fingerprint)) add(d.MemberUid, "配筋草案", "草案依据的模型已变更，原草案保留待复核。");
            add("项目", "配筋设计", "本版提供草案编辑与实配面积统计；自动规范配筋、承载/裂缝/构造验算尚未接入。");
            add("项目", "生产深化", "吊点、预埋件、加工下料规则及脱模/翻转/吊装/运输等适用阶段验算尚待补齐。");
            add("项目", "成套出图", "二维图纸为可编辑草稿，待生产校审。");
            return list;
        }
        public static List<RebarRuleSource> Sources()
        {
            var rows = new List<RebarRuleSource>();
            string[] codes = { "GB 55001-2021", "GB 55002-2021", "GB 55006-2021", "GB 55008-2021", "GB 55032-2022" };
            string[] names = { "工程结构通用规范", "建筑与市政工程抗震通用规范", "钢结构通用规范", "混凝土结构通用规范", "建筑与市政工程施工质量控制通用规范" };
            for (int i = 0; i < codes.Length; i++) rows.Add(new RebarRuleSource { Code = codes[i], Name = names[i], Role = "适用强制要求优先", State = "资料已获取 · 条文引擎待实现" });
            rows.Add(new RebarRuleSource { Code = "T/CECS 604-2019", Name = "装配式多层混凝土结构技术规程", Role = "专用体系参考", State = "适用条款待映射" });
            rows.Add(new RebarRuleSource { Code = "T/CECS 809-2022", Name = "螺栓连接多层全装配式混凝土墙板结构技术规程", Role = "用户指定采用", State = "征求意见稿 · 保留草案来源" });
            rows.Add(new RebarRuleSource { Code = "T/CECS 1408-2023", Name = "低多层螺栓拼接装配式混凝土墙板建筑技术规程", Role = "专用体系参考", State = "适用条款待映射" });
            rows.Add(new RebarRuleSource { Code = "DBJ51/T 178-2021", Name = "四川省螺栓连接装配式混凝土低层房屋技术标准", Role = "仅技术参考", State = "不自动作为强制判定依据" });
            return rows;
        }
        public static void Save(string path, RebarProject project)
        {
            ValidateProject(project);
            string full = Path.GetFullPath(path), tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonConvert.SerializeObject(project, Formatting.Indented), new UTF8Encoding(false));
                if (new FileInfo(tmp).Length > 256L * 1024 * 1024) throw new InvalidDataException("项目记录超过 256 MB，未覆盖已有记录。");
                if (File.Exists(full)) File.Replace(tmp, full, full + ".bak"); else File.Move(tmp, full);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        public static RebarProject Load(string path)
        {
            // Deepening records include connection meshes; a normal two-floor project
            // can exceed 32 MB. Keep a bounded workspace limit, separate from imports.
            if (new FileInfo(path).Length > 256L * 1024 * 1024) throw new InvalidDataException("项目记录超过 256 MB。");
            string json = File.ReadAllText(path);
            JObject root;
            using (var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 64, DateParseHandling = DateParseHandling.None }) root = JObject.Load(reader);
            if ((string)root["SchemaVersion"] != "easybim-rebar-workspace/1.0") throw new InvalidDataException("不是支持的配筋工作台记录。");
            foreach (var name in new[] { "Id", "Model", "Drafts", "Batches", "Sheets", "History", "NextSheetNumber", "Revision" })
                if (root[name] == null || root[name].Type == JTokenType.Null) throw new InvalidDataException("项目记录缺少字段：" + name);
            var p = JsonConvert.DeserializeObject<RebarProject>(json, Settings()); ValidateProject(p); return p;
        }
        public static void ValidateProject(RebarProject p)
        {
            if (p == null || p.SchemaVersion != "easybim-rebar-workspace/1.0" || string.IsNullOrWhiteSpace(p.Id)
                || p.Drafts == null || p.Batches == null || p.Sheets == null || p.History == null || p.Revision < 1 || p.NextSheetNumber < 1)
                throw new InvalidDataException("项目记录结构无效。");
            ValidateModel(p.Model);
            if (p.Drafts.Any(d => d == null) || p.Drafts.Select(d => d.MemberUid).Distinct().Count() != p.Drafts.Count) throw new InvalidDataException("草案重复或缺失。");
            foreach (var draft in p.Drafts) ValidateDraft(draft);
            if (p.Batches.Any(b => b == null || string.IsNullOrWhiteSpace(b.Id) || string.IsNullOrWhiteSpace(b.FileSha256) || b.Members == null || b.Mappings==null)
                || p.Batches.Select(b => b.Id).Distinct().Count() != p.Batches.Count) throw new InvalidDataException("结果批次无效。");
            foreach (var b in p.Batches)
            {
                if (string.IsNullOrWhiteSpace(b.SourceSoftware) || string.IsNullOrWhiteSpace(b.SourceModelId) || string.IsNullOrWhiteSpace(b.SourceRevision) || string.IsNullOrWhiteSpace(b.SignConvention)
                    || b.Mappings.Any(m => m == null || string.IsNullOrWhiteSpace(m.ExternalId) || string.IsNullOrWhiteSpace(m.ModelUid))
                    || b.Mappings.Select(m => m.ExternalId).Distinct().Count() != b.Mappings.Count || b.Mappings.Select(m => m.ModelUid).Distinct().Count() != b.Mappings.Count)
                    throw new InvalidDataException("结果来源或构件对应无效。");
                if (b.SourceSchema != "easybim-external-forces/1.0" || b.Members.Count == 0 || b.Members.Select(m => m == null ? null : m.Uid).Distinct().Count() != b.Members.Count)
                    throw new InvalidDataException("结果批次契约无效。");
                foreach (var m in b.Members)
                {
                    if (m == null || string.IsNullOrWhiteSpace(m.Uid) || (m.Kind != "wall" && m.Kind != "slab") || m.Values == null || m.Values.Count == 0
                        || m.Values.Any(v => v == null || !Finite(v.Value) || string.IsNullOrWhiteSpace(v.Combination) || string.IsNullOrWhiteSpace(v.Section) || string.IsNullOrWhiteSpace(v.LimitState) || !ForceNames.Contains(v.Component)
                            || v.Unit != (v.Component.StartsWith("M") ? "N" : "N/mm")))
                        throw new InvalidDataException("保存的构件内力数据无效。");
                    ValidateAxes(m);
                    if (string.IsNullOrWhiteSpace(m.FaceDefinition) || m.Values.Any(v => !new[] { "ULS", "SLS-characteristic", "SLS-frequent", "SLS-quasi-permanent" }.Contains(v.LimitState))) throw new InvalidDataException("结果面层或极限状态无效。");
                    if(m.Values.GroupBy(v=>JsonConvert.SerializeObject(new[]{v.Combination,v.Section,v.LimitState})).Any(g=>g.Count()!=8 || g.Select(v=>v.Component).Distinct().Count()!=8))throw new InvalidDataException("同时内力记录不完整或重复。");
                }
                if (b.Mappings.Any(m => !b.Members.Any(source => source.Uid == m.ExternalId))) throw new InvalidDataException("对应关系引用不存在的外部构件。");
            }
            if (p.SelectedBatchId != null && !p.Batches.Any(b => b.Id == p.SelectedBatchId)) throw new InvalidDataException("选中批次不存在。");
            if (p.Sheets.Any(s => s == null || string.IsNullOrWhiteSpace(s.Number) || string.IsNullOrWhiteSpace(s.TargetUid))
                || p.Sheets.Select(s => s.Number).Distinct().Count() != p.Sheets.Count
                || p.Sheets.Select(s => s.Kind + ":" + s.TargetUid).Distinct().Count() != p.Sheets.Count)
                throw new InvalidDataException("图纸目录编号或对象重复。");
            if (p.Sheets.Any(s => { int n; return !s.Number.StartsWith("R-") || !int.TryParse(s.Number.Substring(2), out n) || n >= p.NextSheetNumber || n < 1; }))
                throw new InvalidDataException("图号计数器与既有图纸不一致。");
        }
    }
}
