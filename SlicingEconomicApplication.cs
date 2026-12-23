using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    // A detached application record: later quotations never rewrite this snapshot.
    public static class SlicingEconomicApplication
    {
        private static readonly Dictionary<string,string> SessionRecords=new Dictionary<string,string>();
        public static JObject Freeze(SlicingCandidatePreview candidate, SlicingCostProfile profile, bool economic)
        {
            return JObject.FromObject(new {
                schema="easybim-economic-application-v1", applied_at=DateTimeOffset.Now,
                economic_evaluation=economic, scheme_id=candidate.SchemeId, transport_mode=candidate.TransportMode,
                cost_basis="墙板和楼板估算差异成本，非项目总造价",
                project_profile=profile, candidate=candidate
            });
        }
        public static string ModelKey(IEnumerable<DbElement> elements)
        {
            var ids=elements.Where(e=>e is EbWallPanel || e is EbSlab).Select(e=>e.UniqueId)
                .Distinct().OrderBy(s=>s,StringComparer.Ordinal).ToArray();
            if(ids.Length==0)return null;
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n",ids)))).Replace("-","");
        }
        private static IEnumerable<DbElement> ModelElements(Document doc)
        {
            var views=new Dictionary<string,View>();
            if(doc.ActiveView2D!=null)views[doc.ActiveView2D.UniqueId]=doc.ActiveView2D;
            var floors=doc.GetViews(ViewFilter.FloorView);
            if(floors!=null)foreach(var f in floors){var v=doc.GetViewByUniqueId(f.UniqueId);if(v!=null)views[v.UniqueId]=v;}
            return views.Values.SelectMany(v=>doc.GetElements(v)).ToList();
        }
        private static string RecordPath(string key)
        { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EasyBIM","EconomicApplications",key+".json"); }
        public static string Save(Document doc,JObject record)
        {
            var elements=ModelElements(doc).ToList();
            var key=ModelKey(elements);
            if(key==null)throw new InvalidOperationException("模型中没有可关联的墙板或楼板。");
            record=(JObject)record.DeepClone();
            record["component_ids"]=new JArray(elements.Where(e=>e is EbWallPanel||e is EbSlab).Select(e=>e.UniqueId).Distinct());
            lock(SessionRecords)SessionRecords[key]=record.ToString(Formatting.None);
            record["model_signature"]=StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc));
            lock(SessionRecords)SessionRecords[key]=record.ToString(Formatting.None);
            return SaveRecord(RecordPath(key),record);
        }
        private static string SaveRecord(string path,JObject record)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temp,record.ToString(Formatting.Indented),Encoding.UTF8);
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
            return path;
        }
        public static SlicingNodeDimensions NodesFor(Document doc)
        {
            if(doc==null)return null;
            var elements=ModelElements(doc).ToList();
            var key=ModelKey(elements);if(key==null)return null;
            string json;lock(SessionRecords)SessionRecords.TryGetValue(key,out json);
            var path=RecordPath(key);
            if(json==null)
            {
                if(!File.Exists(path))
                {
                    var ids=new HashSet<string>(elements.Where(e=>e is EbWallPanel||e is EbSlab).Select(e=>e.UniqueId));
                    // Adding/removing a panel changes the key, but must not silently disable the guard.
                    lock(SessionRecords)foreach(var saved in SessionRecords.Values)RequireNoPartialMatch(JObject.Parse(saved),ids);
                    var folder=Path.GetDirectoryName(path);
                    if(Directory.Exists(folder))foreach(var file in Directory.EnumerateFiles(folder,"*.json"))
                    {
                        JObject prior;
                        try{prior=JObject.Parse(File.ReadAllText(file));}catch(JsonException){continue;}
                        RequireNoPartialMatch(prior,ids);
                    }
                    return null;
                }
                json=File.ReadAllText(path);
            }
            var record=JObject.Parse(json);
            var nodes=ReadNodes(record);
            if(nodes!=null&&(string)record["model_signature"]!=StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc)))
                throw new InvalidOperationException("模型几何或构造已变化，原经济评价已失效，请重新评价方案后布置节点。");
            return nodes;
        }
        private static SlicingNodeDimensions ReadNodes(JObject record)
        {
            if((string)record["schema"]!="easybim-economic-application-v1")throw new InvalidOperationException("经济应用记录格式不正确。");
            if((bool?)record["economic_evaluation"]!=true)return null;
            var nodes=record["project_profile"]?["Nodes"]?.ToObject<SlicingNodeDimensions>();
            if(nodes==null)throw new InvalidOperationException("经济应用记录缺少节点参数，请重新核对经济方案。");
            nodes.Validate();return nodes;
        }
        private static void RequireNoPartialMatch(JObject prior,HashSet<string> ids)
        {
            if((bool?)prior["economic_evaluation"]==true&&prior["component_ids"] is JArray priorIds&&priorIds.Any(id=>ids.Contains((string)id)))
                throw new InvalidOperationException("构件集合已变化，原经济评价已失效，请重新生成并评价方案后布置节点。");
        }
        public static double[] Values(SlicingNodeDimensions p,string step)
        {
            switch(step)
            {
                case "L":return new[]{p.CornerLeg,p.VerticalHeight,p.PlateThickness,p.BoltDiameter,p.GrooveExtension,p.GrooveDepth};
                case "straight":return new[]{p.VerticalWidth,p.VerticalHeight,p.PlateThickness,p.GrooveExtension,p.GrooveDepth,p.BoltDiameter};
                case "slab":return new[]{p.SlabWidth,p.SlabHeight,p.PlateThickness,p.BoltDiameter,p.EdgeDistance,p.SlabBoltCount,p.SlabGap,p.GrooveExtension,p.GrooveDepth};
                case "composite":return new[]{p.CompositeStraightWidth,p.CompositeStraightHeight,p.CompositeLWidth,p.CompositeLeg,p.PlateThickness,p.BoltDiameter,p.EdgeDistance,p.GrooveExtension,p.GrooveDepth,p.HoleDepth};
                default:throw new ArgumentException("未知节点步骤。",nameof(step));
            }
        }
        public static void RequireMatching(SlicingNodeDimensions expected,string step,params double[] actual)
        {
            if(expected==null)return;
            var wanted=Values(expected,step);
            if(wanted.Length!=actual.Length||wanted.Where((value,i)=>double.IsNaN(actual[i])||double.IsInfinity(actual[i])||Math.Abs(value-actual[i])>0.000001).Any())
                throw new InvalidOperationException("节点参数与已应用经济方案不一致，已停止布置。请关闭并重新打开节点窗口载入方案参数；如需修改构造，请重新进行经济评价。方案参数："+string.Join(" / ",wanted.Select(x=>x.ToString("0.######",CultureInfo.CurrentCulture))));
        }
    }
}
