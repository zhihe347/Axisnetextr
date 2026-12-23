using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    /// <summary>Persist complete four-edge source facts, without promoting a
    /// candidate relation or substituting an old snapshot for a current one.</summary>
    public static class CompleteSupportContext
    {
        private static bool Finite(JToken token)
        {
            if(token==null||(token.Type!=JTokenType.Float&&token.Type!=JTokenType.Integer))return false;
            double number=(double)token;return !double.IsNaN(number)&&!double.IsInfinity(number);
        }
        private static JObject ValidSnapshot(JToken value,string slabId,string direction,HashSet<string> wallIds,decimal? gap)
        {
            var original=value as JObject;
            if(original==null||(direction!="X"&&direction!="Y")||(string)original["slab_id"]!=slabId||(string)original["span_direction"]!=direction)return null;
            var edges=original["edges"] as JArray;
            if(edges==null||edges.Count!=4||edges.Any(e=>!(e is JObject))||edges.Select(e=>(string)e["edge_id"]).Any(string.IsNullOrWhiteSpace)
                ||edges.Select(e=>(string)e["edge_id"]).Distinct().Count()!=4)return null;
            var copy=(JObject)original.DeepClone();
            foreach(JObject edge in (JArray)copy["edges"])
            {
                var coordinates=edge["coordinates_xy_mm"] as JArray;var segments=edge["segments"] as JArray;
                if(coordinates==null||coordinates.Count!=4||!coordinates.All(Finite)||segments==null||segments.Any(s=>!(s is JObject))
                    ||edge["required_for_span_direction"]?.Type!=JTokenType.Boolean||string.IsNullOrWhiteSpace((string)edge["source_basis"]))return null;
                double x0=(double)coordinates[0],y0=(double)coordinates[1],x1=(double)coordinates[2],y1=(double)coordinates[3];
                bool horizontal=y0==y1,vertical=x0==x1;if(horizontal==vertical)return null;
                double lo=horizontal?Math.Min(x0,x1):Math.Min(y0,y1),hi=horizontal?Math.Max(x0,x1):Math.Max(y0,y1);
                foreach(JObject segment in segments)
                {
                    string status=(string)segment["relation_status"];var interval=segment["effective_interval_mm"] as JArray;
                    string wallId=(string)segment["wall_id"];
                    if(!string.IsNullOrEmpty(wallId)&&!wallIds.Contains(wallId)||(status!="confirmed"&&status!="candidate")
                        ||interval==null||interval.Count!=2||!interval.All(Finite)||(double)interval[0]<(lo-1e-6)||(double)interval[1]>(hi+1e-6)
                        ||(double)interval[1]<=(double)interval[0]||(bool?)segment["gap_already_deducted"]!=false)return null;
                    segment["installation_gap_mm"]=gap.HasValue?(JToken)new JValue(gap.Value):JValue.CreateNull();
                }
            }
            return copy;
        }
        private static void RemoveManualReviews(JObject snapshot)
        {
            foreach(JObject edge in (JArray)snapshot["edges"])
            {
                if((bool?)edge["required_for_span_direction"]!=false)continue;
                bool wasReviewed=((string)edge["auxiliary_support_design_status"]=="confirmed_auxiliary_support"||(string)edge["auxiliary_support_design_status"]=="confirmed_contact_only");
                foreach(JObject segment in (JArray)edge["segments"])
                {
                    string original=(string)segment["source_relation_status"];
                    if(original=="confirmed"||original=="candidate")segment["relation_status"]=original;
                    else if(wasReviewed)segment["relation_status"]="candidate";
                }
                edge["auxiliary_support_design_status"]="not_classified_by_source";
                edge.Remove("auxiliary_support_review_basis");edge.Remove("auxiliary_support_review_fingerprint");
            }
        }
        public static int RestoreAndStore(JObject source,string directory,decimal? gap){return RestoreAndStore(source,directory,gap,null);}
        public static int RestoreAndStore(JObject source,string directory,decimal? gap,SlicingCostProfile profile)
        {
            var raw=source["source_elements"] as JArray;var elements=raw?.ToObject<LayoutInputElement[]>();
            string fingerprint=(string)source["source_fingerprint"];
            if(elements==null||fingerprint==null||fingerprint.Length!=64||fingerprint.Any(c=>!Uri.IsHexDigit(c))
                ||StructuralLayoutWorkflow.InputFingerprint(elements)!=fingerprint)throw new InvalidOperationException("完整支承上下文的源模型指纹不一致。");
            var snapshots=source["actual_support_edge_snapshots"] as JObject;
            if(snapshots==null){snapshots=new JObject();source["actual_support_edge_snapshots"]=snapshots;}
            var wallIds=new HashSet<string>(elements.Where(e=>e.Kind=="wall").Select(e=>e.Id));
            string path=Path.Combine(directory,fingerprint+".json");JObject prior=null;int restored=0;
            if(File.Exists(path))
            {
                try
                {
                    var record=JObject.Parse(File.ReadAllText(path,Encoding.UTF8));var priorRaw=record["source_elements"] as JArray;
                    if((string)record["schema"]=="easybim-complete-support-context-v1"&&(string)record["source_fingerprint"]==fingerprint
                        &&priorRaw!=null&&StructuralLayoutWorkflow.InputFingerprint(priorRaw.ToObject<LayoutInputElement[]>())==fingerprint)prior=record;
                }
                catch(Exception error) when(error is IOException||error is Newtonsoft.Json.JsonException||error is ArgumentException)
                {source["complete_support_context_cache_note"]=error.Message;}
            }
            foreach(var slab in elements.Where(e=>e.Kind=="slab"))
            {
                // Even an unconfirmed current record is authoritative.
                if(snapshots[slab.Id]!=null)continue;
                string direction=(string)JObject.Parse((string)JObject.Parse(slab.Content)["scalar"])["LayoutSpanDirection"];
                var recovered=ValidSnapshot(prior?["actual_support_edge_snapshots"]?[slab.Id],slab.Id,direction,wallIds,gap);
                if(recovered==null)continue;
                RemoveManualReviews(recovered);
                if(profile!=null)CompleteConstraintSourceCapture.ApplyAuxiliaryReviews(profile,fingerprint,slab.Id,(JArray)recovered["edges"]);
                recovered["recovered_from"]=path;snapshots[slab.Id]=recovered;restored++;
            }
            source["complete_support_context_recovery"]=new JObject{["matching_model_fingerprint"]=fingerprint,["restored_slab_count"]=restored};
            if(snapshots.Properties().Any())
            {
                Directory.CreateDirectory(directory);string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                var cached=(JObject)snapshots.DeepClone();foreach(var entry in cached.Properties())RemoveManualReviews((JObject)entry.Value);
                var record=new JObject{["schema"]="easybim-complete-support-context-v1",["source_fingerprint"]=fingerprint,
                    ["source_elements"]=raw.DeepClone(),["actual_support_edge_snapshots"]=cached};
                File.WriteAllText(temp,record.ToString(),new UTF8Encoding(false));
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }
            return restored;
        }
    }
    /// <summary>Recover existing relation facts only for an identical source model.</summary>
    public static class ConstraintSupportContext
    {
        private static bool Matches(JObject current,JObject prior)
        {
            string fingerprint=(string)current["source_fingerprint"];
            if(string.IsNullOrEmpty(fingerprint)||(string)prior?["source_fingerprint"]!=fingerprint)return false;
            var raw=prior["source_elements"] as JArray;
            return raw!=null&&StructuralLayoutWorkflow.InputFingerprint(raw.ToObject<LayoutInputElement[]>())==fingerprint;
        }
        private static JObject RecoverOne(JObject prior,string slabId,HashSet<string> wallIds,string direction,decimal? gap)
        {
            var original=prior["slab_support_snapshots"]?[slabId] as JObject;
            if(original==null||(string)original["slab_id"]!=slabId||(string)original["span_direction"]!=direction)return null;
            var copy=(JObject)original.DeepClone();var segments=copy["support_segments"] as JArray;
            if(segments==null||segments.Count==0)return null;
            var bindings=prior["existing_structure"]?["Bindings"] as JArray??new JArray();
            foreach(JObject segment in segments)
            {
                string wall=(string)segment["wall_id"];
                if(!wallIds.Contains(wall))
                {
                    // Older capture chose the first member binding, which may
                    // identify its opening. Resolve by existing member identity,
                    // never by geometric guessing or a new support inference.
                    var memberIds=bindings.Where(b=>(string)b["NativeId"]==wall).Select(b=>(string)b["MemberId"]).Distinct().ToArray();
                    if(memberIds.Length!=1)return null;
                    var candidates=bindings.Where(b=>(string)b["MemberId"]==memberIds[0]&&wallIds.Contains((string)b["NativeId"])).Select(b=>(string)b["NativeId"]).Distinct().ToArray();
                    if(candidates.Length!=1)return null;
                    segment["legacy_binding_native_id"]=wall;segment["wall_id"]=candidates[0];
                }
                if(string.IsNullOrEmpty((string)segment["source_relation_id"]))return null;
                segment["installation_gap_mm"]=gap.HasValue?(JToken)new JValue(gap.Value):JValue.CreateNull();
            }
            return copy;
        }
        public static int RestoreAndStore(JObject source,string cacheDirectory,string priorRunsDirectory,decimal? gap)
        {
            var elements=((JArray)source["source_elements"]).ToObject<LayoutInputElement[]>();
            string fingerprint=(string)source["source_fingerprint"];
            if(fingerprint==null||fingerprint.Length!=64||fingerprint.Any(c=>!Uri.IsHexDigit(c))||StructuralLayoutWorkflow.InputFingerprint(elements)!=fingerprint)
                throw new InvalidOperationException("当前模型指纹不一致，不能恢复支承上下文。");
            var slabs=elements.Where(e=>e.Kind=="slab").ToArray();if(slabs.Length==0)return 0;
            var wallIds=new HashSet<string>(elements.Where(e=>e.Kind=="wall").Select(e=>e.Id));
            var supports=source["slab_support_snapshots"] as JObject;
            if(supports==null){source["slab_support_snapshots"]=new JObject();supports=(JObject)source["slab_support_snapshots"];}
            int restored=0;var recoveredFrom=new JArray();string cachePath=Path.Combine(cacheDirectory,fingerprint+".json");
            var files=new List<string>();if(File.Exists(cachePath))files.Add(cachePath);
            if(Directory.Exists(priorRunsDirectory))
                files.AddRange(Directory.EnumerateDirectories(priorRunsDirectory).Where(d=>Path.GetFileName(d).Length==32&&Path.GetFileName(d).All(Uri.IsHexDigit))
                    .Select(d=>Path.Combine(d,"model.json")).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc));
            foreach(string file in files)
            {
                if(slabs.All(e=>supports[e.Id]!=null))break;
                JObject prior;
                try{var record=JObject.Parse(File.ReadAllText(file,Encoding.UTF8));prior=record["input"] as JObject??record;if(!Matches(source,prior))continue;}
                catch(Exception ex) when(ex is IOException||ex is Newtonsoft.Json.JsonException||ex is ArgumentException){continue;}
                foreach(var slab in slabs.Where(e=>supports[e.Id]==null))
                {
                    var scalar=JObject.Parse((string)JObject.Parse(slab.Content)["scalar"]);string direction=(string)scalar["LayoutSpanDirection"];
                    var recovered=RecoverOne(prior,slab.Id,wallIds,direction,gap);if(recovered==null)continue;
                    recovered["recovered_from"]=file;supports[slab.Id]=recovered;restored++;
                    if(!recoveredFrom.Any(t=>(string)t==file))recoveredFrom.Add(file);
                }
            }
            source["support_context_recovery"]=new JObject{["restored_slab_count"]=restored,["matching_model_fingerprint"]=fingerprint,["sources"]=recoveredFrom};
            if(supports.Properties().Any())
            {
                Directory.CreateDirectory(cacheDirectory);
                var context=new JObject{["schema"]="easybim-support-context-v1",["source_fingerprint"]=fingerprint,["source_elements"]=source["source_elements"].DeepClone(),["slab_support_snapshots"]=supports.DeepClone()};
                string temp=cachePath+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.WriteAllText(temp,context.ToString(),new UTF8Encoding(false));
                if(File.Exists(cachePath))File.Replace(temp,cachePath,null);else File.Move(temp,cachePath);
            }
            return restored;
        }
    }
}
