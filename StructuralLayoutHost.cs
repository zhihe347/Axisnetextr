using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Axisnetextr
{
    [CommandType("Complex", "05A. 结构布置")]
    public sealed class Cmd_05A_StructuralLayout : IExternalCommand
    {
        public Result Execute(ExternalCommandData data)
        {
            data.UI.RunInMainThread(() =>
            {
                try { new StructuralLayoutWindow(data.Document).ShowDialog(); }
                catch (Exception ex) { System.Windows.MessageBox.Show(ex.Message, "结构布置"); }
            });
            return Result.Succeeded;
        }
    }

    public static class StructuralLayoutHost
    {
        private sealed class State { public State() { } public LayoutReviewPackage Package; }
        private static readonly ConditionalWeakTable<Document, State> States = new ConditionalWeakTable<Document, State>();
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None };
        public static LayoutReviewPackage Clone(LayoutReviewPackage p)
        { return p == null ? null : JsonConvert.DeserializeObject<LayoutReviewPackage>(JsonConvert.SerializeObject(p), Settings); }
        public static LayoutReviewPackage Current(Document doc) { return Clone(States.GetOrCreateValue(doc).Package); }
        public static void Set(Document doc, LayoutReviewPackage p) { States.GetOrCreateValue(doc).Package = Clone(p); }
        public static void Invalidate(Document doc)
        {
            var p = States.GetOrCreateValue(doc).Package;
            if (p != null) { p.ConfirmedFingerprint = null; p.ConfirmedUtc = null; }
        }
        private static double[] Points(DbElement e)
        {
            if (e.ConPts == null) return new double[0];
            return e.ConPts.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray();
        }
        private static string ScalarContent(DbElement e)
        {
            var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (var p in e.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (!p.CanRead || p.GetIndexParameters().Length != 0) continue;
                var t = p.PropertyType;
                if (t.IsEnum || t.IsPrimitive || t == typeof(string) || t == typeof(decimal))
                {
                    object value = p.GetValue(e, null);
                    // v6 only appends review metadata. Preserve existing v5
                    // physical input stamps when opening an unchanged model.
                    if(e is EbWallPanel||e is EbSlab)
                    {
                        if((p.Name=="SlicingReviewStatus"||p.Name=="CantileverRootEdge")&&string.IsNullOrEmpty(value as string))continue;
                        if(p.Name=="Version"&&value is int version&&(version==6||e is EbSlab&&version==7))value=5;
                    }
                    if (value is double && !StructuralLayoutWorkflow.Finite((double)value))
                        throw new InvalidOperationException("构件参数非有限数值：" + e.UniqueId + " / " + p.Name);
                    fields[p.Name] = value;
                }
            }
            return JsonConvert.SerializeObject(fields, Formatting.None);
        }
        public static List<LayoutInputElement> Capture(Document doc)
        {
            var result = new List<LayoutInputElement>(); var seen = new HashSet<string>();
            var views = new List<View>();
            var floors = doc.GetViews(ViewFilter.FloorView);
            if (floors != null) foreach (var f in floors)
            { var v = doc.GetViewByUniqueId(f.UniqueId); if (v != null) views.Add(v); }
            if (views.Count == 0 && doc.ActiveView2D != null) views.Add(doc.ActiveView2D);
            foreach (var v in views)
            {
                var all = doc.GetElements(v).ToList();
                string axes = JsonConvert.SerializeObject(all.Where(e => e.GetType().Name.Contains("Axis"))
                    .OrderBy(e => e.UniqueId).Select(e => new { id = e.UniqueId, points = Points(e) }));
                foreach (var e in all)
                {
                    string kind = e is EbWallPanel ? "wall" : e is EbSlab ? "slab" : e is EbWallHole ? "opening" : null;
                    if (kind == null || !seen.Add(e.UniqueId)) continue;
                    var points = Points(e);
                    if (points.Length < (kind == "slab" ? 12 : 6))
                        throw new InvalidOperationException($"楼层 {v.ViewName} / 构件 {e.UniqueId}：Geometry 控制点不足。");
                    var w = e as EbWallPanel; var s = e as EbSlab; var h = e as EbWallHole;
                    string invalidField=w!=null&&w.TopBaseElev<=w.BotBaseElev?"TopBaseElev / BotBaseElev":
                        (w!=null&&w.Thickness<=0||s!=null&&s.Thickness<=0)?"Thickness":
                        h!=null&&h.OpeningWidth<=0?"OpeningWidth":h!=null&&h.OpeningHeight<=0?"OpeningHeight":null;
                    if(invalidField!=null)throw new InvalidOperationException($"楼层 {v.ViewName} / 构件 {e.UniqueId}：{invalidField} 尺寸无效。");
                    result.Add(new LayoutInputElement {
                        Id = e.UniqueId, FloorId = v.UniqueId, FloorName = v.ViewName, Kind = kind,
                        Geometry = points,
                        Content = JsonConvert.SerializeObject(new { scalar = ScalarContent(e), axes = axes, bottom = v.BotLevel, top = v.TopLevel }),
                        Hint = kind == "wall" ? "建筑生成的墙体：承重身份、上下对应和洞口上部构造待核" :
                               kind == "slab" ? "楼板/屋面：实际板边、洞口、板型及支承边待核；雨棚区域请排除" :
                               "洞口：原生成值可能含默认窗台或高度，须按图核对"
                    });
                }
            }
            foreach (var e in result.Where(x => x.Kind == "wall"))
            {
                var g = e.Geometry;
                var matches = result.Where(x => x.Kind == "wall" && x.FloorId != e.FloorId &&
                    SamePlanLine(g, x.Geometry)).Select(x => x.FloorName).Distinct().ToList();
                if (matches.Count > 0) e.Hint += "；其他楼层有同线重叠墙：" + string.Join("、", matches) + "（非传力验证）";
            }
            return result;
        }
        private static bool SamePlanLine(double[] a, double[] b)
        {
            double dx=a[3]-a[0],dy=a[4]-a[1],len=Math.Sqrt(dx*dx+dy*dy);
            if(len<1) return false;
            double d1=Math.Abs((b[0]-a[0])*dy-(b[1]-a[1])*dx)/len;
            double d2=Math.Abs((b[3]-a[0])*dy-(b[4]-a[1])*dx)/len;
            double t1=((b[0]-a[0])*dx+(b[1]-a[1])*dy)/len;
            double t2=((b[3]-a[0])*dx+(b[4]-a[1])*dy)/len;
            return d1<=1 && d2<=1 && Math.Min(len,Math.Max(t1,t2))-Math.Max(0,Math.Min(t1,t2))>1;
        }
        public static bool TryGetSelection(Document doc, out HashSet<string> ids, out string reason)
        {
            ids = null;
            if (ArchitecturalWorkflowHost.Current(doc).Sources.Count > 0)
            {
                return ArrangementModelHost.TrySelection(doc,ArchitecturalWorkflowHost.Current(doc),out ids,out reason);
            }
            if(ArrangementModelHost.HasTrackedElements(doc)){reason="模型来自结构布置，请先打开对应的建筑与结构布置项目记录。";return false;}
            var p = Current(doc);
            if (p == null) { reason = "请先打开“结构布置”，读取当前模型、逐项审核并确认后再进行构件拆分。"; return false; }
            try
            {
                if (!StructuralLayoutWorkflow.CanSlice(p, Capture(doc), out reason)) return false;
                ids = StructuralLayoutWorkflow.SelectedIds(p); return true;
            }
            catch(Exception ex) { reason = "结构布置输入核对失败：" + ex.Message; return false; }
        }
        internal static string ModelToken(string fingerprint) => "existing-model:" + fingerprint;
        public static bool TryGetSlicingInput(Document doc,bool directExistingModel,out HashSet<string> ids,out string token,out string reason)
        {
            token=null;ids=null;
            if(!directExistingModel)
            {
                if(!TryGetSelection(doc,out ids,out reason))return false;
                token=ConfirmedToken(doc);return true;
            }
            try
            {
                var input=Capture(doc);
                if(!input.Any(e=>e.Kind=="wall"||e.Kind=="slab"))
                {reason="当前模型没有可划分的原生墙板或楼板。请先打开之前建立的模型。";return false;}
                ids=new HashSet<string>(input.Select(e=>e.Id));
                token=ModelToken(StructuralLayoutWorkflow.InputFingerprint(input));
                reason=null;return true;
            }
            catch(Exception ex){reason="已有模型读取失败："+ex.Message;return false;}
        }
        public static void RequireSlicingInputUnchanged(Document doc,bool directExistingModel,string token)
        {
            // Older saved candidates may still carry a layout token.
            if(!string.IsNullOrEmpty(token))directExistingModel=token.StartsWith("existing-model:",StringComparison.Ordinal);
            if(!directExistingModel){RequireUnchanged(doc,token);return;}
            HashSet<string> ids;string current,reason;
            if(!TryGetSlicingInput(doc,true,out ids,out current,out reason)||string.IsNullOrEmpty(token)||token!=current)
                throw new InvalidOperationException("模型写入已停止：已有模型在方案生成后发生变化，请重新生成划分方案。\n"+reason);
        }
        public static string ConfirmedToken(Document doc)
        { var architecture=ArchitecturalWorkflowHost.Current(doc);if(architecture.Sources.Count>0)return architecture.Structure?.BuiltStamp+":"+architecture.Structure?.ModelStamp;var p = Current(doc); return p == null ? null : p.ConfirmedFingerprint; }
        public static void RequireUnchanged(Document doc, string token)
        {
            HashSet<string> ids; string reason;
            if (!TryGetSelection(doc, out ids, out reason) || token != ConfirmedToken(doc))
                throw new InvalidOperationException("模型写入已停止：结构布置在方案生成后发生变化，请重新确认并生成方案。\n" + reason);
        }
    }
}
