using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    /// <summary>Full solver process and read-only native callback scheduling.
    /// The supplied Dispatcher keeps Document/native work on the host thread.
    /// Separate run directories and exact context hashes reject stale replies.</summary>
    public static class CompleteConstraintRunner
    {
        internal static string ServiceRoot()
        {
            string configured = Environment.GetEnvironmentVariable("EASYBIM_SERVICES");
            if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured) &&
                (File.Exists(Path.Combine(configured,"complete","complete_workflow_cli.py")) ||
                 File.Exists(Path.Combine(configured,"constraint_workflow.py")))) return Path.GetFullPath(configured);
            var assembly = new DirectoryInfo(Path.GetDirectoryName(typeof(CompleteConstraintRunner).Assembly.Location));
            for (var dir = assembly; dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName,"services");
                if (File.Exists(Path.Combine(candidate,"complete","complete_workflow_cli.py")) ||
                    File.Exists(Path.Combine(candidate,"constraint_workflow.py"))) return candidate;
            }
            return Path.GetFullPath(Path.Combine(assembly.FullName,@"..\services"));
        }

        internal static string ResolveServices(string serviceRoot,out bool development)
        {
            string deployed=Path.Combine(serviceRoot,"complete");
            string checkout=Path.GetFullPath(Path.Combine(serviceRoot,@"..\development\complete-constraints\services"));
            development=!File.Exists(Path.Combine(deployed,"complete_workflow_cli.py"));
            string services=development?checkout:deployed;
            if(!File.Exists(Path.Combine(services,"complete_workflow_cli.py")))
                throw new FileNotFoundException("完整流程服务未安装。",Path.Combine(services,"complete_workflow_cli.py"));
            return services;
        }
        public static string FindPython(string services,bool allowDevelopmentFallback=false)
        {
            string deployed=Path.Combine(Path.GetFullPath(services),"python","python.exe");
            if(File.Exists(deployed))return deployed;
            if(allowDevelopmentFallback)
            {
                string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if(string.IsNullOrWhiteSpace(profile))profile=Environment.GetEnvironmentVariable("USERPROFILE");
                if(!string.IsNullOrWhiteSpace(profile)&&Path.IsPathRooted(profile))
                {
                    string development=Path.Combine(profile,@".cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe");
                    if(File.Exists(development))return development;
                }
            }
            throw new FileNotFoundException("完整流程的独立Python运行时未安装，请安装完整部署包。",deployed);
        }
        private static string Digest(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        private static void WriteAtomic(string path,JObject value,bool replace=false)
        {
            File.WriteAllText(path+".tmp",value.ToString(Formatting.None),new UTF8Encoding(false));
            if(replace)File.Replace(path+".tmp",path,null);
            else File.Move(path+".tmp",path);
        }
        private static bool TryReadRequest(string path,out JObject request)
        {
            request=null;
            try{request=JObject.Parse(File.ReadAllText(path,Encoding.UTF8));return true;}
            catch(IOException error) when((error.HResult&0xffff)==32||(error.HResult&0xffff)==33)
            {
                // A just-published atomic request can briefly be held by the
                // writer or another Windows file observer. Revisit it in the
                // existing cancellable poll; never suppress other I/O errors.
                return false;
            }
        }
        private static JObject ReadProgress(string path,string run)
        {
            try
            {
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                using(var reader=new StreamReader(stream,Encoding.UTF8))
                {
                    var state=JObject.Parse(reader.ReadToEnd());
                    return (string)state["run_id"]==run?state:null;
                }
            }
            catch(IOException){return null;}
            catch(JsonReaderException){return null;}
        }
        private static string ProgressText(JObject state,string operation=null)
        {
            bool ga=operation=="ga_ranked";
            string text;
            switch((string)state?["stage"])
            {
                case "preflight":text="正在核对项目输入";break;
                case "placement_check":text="正在检查调整后的分缝、支承和节点净距";break;
                case "weight_grid_domain":text="正在生成加权划分的候选域";break;
                case "weight_grid_solve":text=state["weights"] is JArray weights
                    ?"正在按成本／板型／竖缝权重 "+string.Join(" / ",weights.Select(weight=>weight+"%"))+" 求解"
                    :"正在求解归一化所需的单目标基准";break;
                case "path_graph":text=ga?"正在构建遗传算法解空间路径图":"正在生成墙板和楼板的分缝路径图";break;
                case "wall_width_tier":text="正在按墙板宽度上限 "+state["wall_width_limit_mm"]+" mm "+(ga?"核验可行域并启动遗传算法":"求解并校核");break;
                case "wall_modulus_fallback":
                    int? fbW=(int?)state["wall_exception_limit"],fbS=(int?)state["slab_exception_limit"];
                    text=fbW.HasValue||fbS.HasValue
                        ?$"原 300 mm 模数无可行组合，正在放宽余尺上限（连续墙最多 {fbW??1} 块，源楼板最多 {fbS??1} 块）求解"
                        :"原墙板模数条件无可行组合，正在求解所需的额外余尺板";
                    break;
                case "selection_objective":
                    text=(string)state["selection_policy"]=="preferred_slab_widths"?"常用板宽优先":"少板优先";
                    return ((int?)state["cut_count"]>0?"已加入初核反馈，正在重新求解":"正在求解")+text+"方案";
                case "preliminary_review":text="正在按原构造校核搭接和模台";break;
                case "adaptive_wall_modulus":text="正在试算少量增加墙板余尺板的备选";break;
                case "adaptive_partition":text="正在试排并核对节点、搭接和上下层对缝";break;
                case "first_partition_preview":text=(bool?)state["has_partition_preview"]==true
                    ?"正在扩大现有方案的候选范围":"正在寻找首个全楼整数划分";break;
                case "first_partition_path_selection":text=(bool?)state["has_partition_preview"]==true
                    ?"正在优化成本、类型和竖缝":"正在组合各墙、楼板的分缝";break;
                case "first_partition_objective":
                    switch((string)state["priority"])
                    {
                        case "modeled_cost_cents":return "正在优化模型估算成本";
                        case "wall_body_type_ratio":return "正在优化墙板板体类型占比";
                        case "vertical_wall_seam_lower_bound_mm":return "正在优化分组内墙板竖缝长度下界";
                        default:return "正在求解节点、洞口与板体组合";
                    }
                case "ranked_partition_refinement":text="正在扩大候选分缝并优化全楼成本";break;
                case "adaptive_pricing":text="正在复核试排的连接和计价条件";break;
                case "master_domain":text=ga?"正在初始化遗传算法染色体会话与跨层约束":"正在准备构件数分组";break;
                case "master_build":text=ga?"正在构建当前宽度分档可行域约束":"正在组装 HiGHS 主问题";break;
                case "master_solve":text=ga?"正在生成当前分档初始可行证与种子解":"HiGHS 正在搜索划分组合";break;
                case "engineering":text="正在校核选中组合";break;
                case "ga_generation":
                    int gaGen=(int?)state["generation"]??0;
                    int gaDone=(int?)state["evaluated_in_gen"]??0;
                    int gaPop=(int?)state["population_size"]??0;
                    text=gaPop>0?$"遗传算法第 {gaGen} 代（{gaDone}/{gaPop}，可行 {(int?)state["feasible_count"]??0} 次）":
                        $"遗传算法第 {gaGen} 代（可行 {(int?)state["feasible_count"]??0} 次）";
                    if((double?)state["best_cost_rmb"] is double bestCost)text+=$"，当前最优 {bestCost:N2} 元";
                    return text;
                case "production":text="正在计算模台排布";break;
                case "connections":text="正在校核搭接与连接";break;
                case "logistics":text="正在校核运输与吊装";break;
                default:return ga?"正在启动遗传算法引擎":"正在启动整数划分";
            }
            if((int?)state["panel_count"] is int panels&&panels>0)text+=$"，共 {panels} 块构件";
            if((int?)state["round"] is int round&&round>0)text+=$"，第 {round} 轮反馈";
            return text;
        }
        public static Task<JObject> RunAsync(string python,string services,string outputRoot,JObject source,
            JObject generationSettings,JObject engineeringParameters,string operation,double? seconds,
            Func<JObject,JObject> nativeGateway,Dispatcher dispatcher,CancellationToken cancel,Action<string> progress=null)
        {
            if(nativeGateway==null)throw new ArgumentNullException(nameof(nativeGateway));
            return RunWithBackgroundGatewayAsync(python,services,outputRoot,source,generationSettings,engineeringParameters,
                operation,seconds,(payload,token)=>dispatcher!=null&&!dispatcher.CheckAccess()
                    ?dispatcher.InvokeAsync(()=>nativeGateway(payload),DispatcherPriority.Normal,token).Task
                    :Task.FromResult(nativeGateway(payload)),cancel,progress);
        }
        internal static async Task<JObject> RunWithBackgroundGatewayAsync(string python,string services,string outputRoot,JObject source,
            JObject generationSettings,JObject engineeringParameters,string operation,double? seconds,
            Func<JObject,CancellationToken,Task<JObject>> nativeGateway,CancellationToken cancel,Action<string> progress=null,
            Action<JObject> stateObserver=null,Action<JObject> previewObserver=null,Action<JObject> bestObserver=null)
        {
            if(!File.Exists(python))throw new FileNotFoundException("完整求解Python环境不存在。",python);
            string script=Path.Combine(services,"complete_workflow_cli.py");
            if(!File.Exists(script))throw new FileNotFoundException("完整求解服务不存在。",script);
            if(nativeGateway==null)throw new ArgumentNullException(nameof(nativeGateway));
            string run=Guid.NewGuid().ToString("N"),directory=Path.Combine(outputRoot,run),bridge=Path.Combine(directory,"native");Directory.CreateDirectory(bridge);
            string input=Path.Combine(directory,"input.json"),output=Path.Combine(directory,"result.json");
            var data=new JObject{["schema"]="easybim-complete-workflow-request-v1",["run_id"]=run,
                ["source"]=source.DeepClone(),["generation_settings"]=generationSettings.DeepClone(),
                ["engineering_parameters"]=engineeringParameters.DeepClone(),["operation"]=operation,
                ["time_limit_seconds"]=seconds.HasValue?(JToken)new JValue(seconds.Value):JValue.CreateNull()};
            if(operation=="opening_review")
            {
                // The worker is versioned with this plug-in and imports the installed
                // geometry engine from the normal service working directory.
                script=Path.Combine(directory,"opening_placement_review.py");
                using(var code=typeof(CompleteConstraintRunner).Assembly.GetManifestResourceStream("Axisnetextr.opening_placement_review.py"))
                {
                    if(code==null)throw new InvalidOperationException("未找到洞口调整模块。");
                    using(var outputCode=new FileStream(script,FileMode.CreateNew,FileAccess.Write,FileShare.None))code.CopyTo(outputCode);
                }
            }
            WriteAtomic(input,data);string context=Digest(File.ReadAllBytes(input));
            using(var process=new Process{StartInfo=new ProcessStartInfo(python,"-B \""+script+"\" \""+input+"\" \""+output+"\""){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=services}})
            {
                cancel.ThrowIfCancellationRequested();process.Start();
                WriteAtomic(Path.Combine(directory,"process-start.json"),new JObject{["pid"]=process.Id,["run_id"]=run,["state"]="running"});
                var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();var handled=new HashSet<string>();
                var clock=Stopwatch.StartNew();long displayedSeconds=-1;
                string progressPath=Path.Combine(directory,"progress.json"),checkpointPath=Path.Combine(directory,"best-so-far.json");
                string previewPath=Path.Combine(directory,"first-partition-preview.json");
                JObject publishedPreview=null;
                JArray publishedPreviews=null;
                DateTime publishedPreviewTime=DateTime.MinValue;
                bool publishedBest=false;
                void PublishBest()
                {
                    if(bestObserver==null||publishedBest||!File.Exists(checkpointPath)||!TryReadRequest(checkpointPath,out var checkpoint))return;
                    var result=checkpoint["result"] as JObject;
                    if((string)checkpoint["checkpoint_context_sha256"]!=context||
                        (string)result?["source_fingerprint"]!=(string)source["source_fingerprint"]||
                        (string)result?["input_token"]!=(string)source["input_token"]||
                        (bool?)result?["result"]?["best"]?["engineering"]?["feasible"]!=true)
                        throw new InvalidDataException("工程可行方案与当前模型或求解请求不匹配。");
                    publishedBest=true;
                    bestObserver(result);
                }
                void PublishPreview()
                {
                    if(!File.Exists(previewPath))return;
                    var stamp=File.GetLastWriteTimeUtc(previewPath);
                    if(stamp==publishedPreviewTime||!TryReadRequest(previewPath,out var checkpoint))return;
                    bool Matches(JToken variant)=>(string)variant?["status"]=="preview_available"&&
                        (string)variant["geometry_result"]?["source_fingerprint"]==(string)source["source_fingerprint"]&&
                        (string)variant["geometry_result"]?["input_token"]==(string)source["input_token"];
                    var preview=checkpoint["first_partition_preview"] as JObject;
                    var variants=checkpoint["partition_previews"] as JArray??new JArray(preview?.DeepClone());
                    if((string)checkpoint["run_id"]!=run||(string)checkpoint["checkpoint_context_sha256"]!=context||
                        !Matches(preview)||variants.Count==0||variants.Any(variant=>!Matches(variant)))
                        throw new InvalidDataException("几何试排结果与当前模型或求解请求不匹配。");
                    publishedPreviewTime=stamp;
                    publishedPreview=preview;
                    var previous=publishedPreviews;
                    publishedPreviews=variants;
                    foreach(var variant in variants.OfType<JObject>())
                        if(previous==null||!previous.Any(row=>JToken.DeepEquals(row,variant)))
                            previewObserver?.Invoke((JObject)variant.DeepClone());
                }
                void PublishProgress(string nativeStage=null)
                {
                    long elapsed=(long)clock.Elapsed.TotalSeconds;
                    if((progress==null&&stateObserver==null)||displayedSeconds==elapsed||cancel.IsCancellationRequested)return;
                    displayedSeconds=elapsed;
                    var state=File.Exists(progressPath)?ReadProgress(progressPath,run):null;
                    string stepText=nativeStage??ProgressText(state,operation);
                    if(operation=="opening_review" || ((string)state?["stage"])?.StartsWith("opening_",StringComparison.Ordinal)==true)
                    {
                        switch((string)state?["stage"])
                        {
                            case "opening_proposals": stepText="部分墙段无法分缝，正在查找可调整位置"; break;
                            case "opening_ends": stepText="检查墙端可用长度"; break;
                            case "opening_openings": stepText="按洞边净距查找位置"; break;
                            case "opening_interfaces": stepText="核对相交墙节点组合"; break;
                            case "opening_junction": stepText="复核内墙及相邻板区"; break;
                            case "opening_verify": stepText="按调整后的洞口重算分缝"; break;
                            default: stepText="检查墙板分缝"; break;
                        }
                    }
                    string status=stepText+"，已用 "+elapsed+" 秒";
                    if(seconds.HasValue&&operation=="ga_ranked")status+=$" / {seconds.Value:0} 秒";
                    var bounds=state?["cost_bounds"];
                    if((double?)bounds?["lower_rmb"] is double lower)
                        status+="。成本下界 "+lower.ToString("N2")+" 元";
                    if((double?)bounds?["best_feasible_rmb"] is double best&&(double?)bounds?["gap_rmb"] is double gap)
                        status+="，最低可行价 "+best.ToString("N2")+" 元，相差 "+gap.ToString("N2")+" 元";
                    if(operation!="ga_ranked"&&(bool?)state?["has_feasible_solution"]==true)status+="。已有通过校核的方案，停止后可查看。";
                    progress?.Invoke(status);
                    if(stateObserver!=null)
                    {
                        var snapshot=new JObject
                        {
                            ["elapsed_seconds"]=elapsed,
                            ["budget_seconds"]=seconds.HasValue?(JToken)new JValue(seconds.Value):JValue.CreateNull(),
                            ["stage_text"]=stepText,
                            ["ga_progress"]=state?["ga_progress"]?.DeepClone(),
                            ["has_feasible_solution"]=state?["has_feasible_solution"]??false
                        };
                        stateObserver(snapshot);
                    }
                }
                bool reported=false;
                try
                {
                    while(!process.HasExited)
                    {
                        cancel.ThrowIfCancellationRequested();
                        PublishPreview();
                        PublishBest();
                        PublishProgress();
                        foreach(string path in Directory.EnumerateFiles(bridge,"*.request.json"))
                        {
                            cancel.ThrowIfCancellationRequested();
                            if(handled.Contains(path))continue;
                            JObject request;if(!TryReadRequest(path,out request))continue;
                            string id=(string)request["request_id"];
                            Guid parsed;
                            if((string)request["schema"]!="easybim-native-exchange-request-v1"||(string)request["run_id"]!=run
                                ||(string)request["context_digest"]!=context||!Guid.TryParseExact(id,"N",out parsed)
                                ||Path.GetFileName(path)!=id+".request.json")throw new InvalidDataException("原生校核请求身份或上下文不匹配。");
                            var payload=(JObject)request["request"];
                            if((string)payload["source_fingerprint"]!=(string)source["source_fingerprint"]||(string)payload["input_token"]!=(string)source["input_token"])
                                throw new InvalidDataException("原生校核请求不属于当前模型。");
                            string workStage=(string)payload["purpose"]=="operation_geometry_domain"?
                                "正在校核原生连接实体与凹槽":"正在校核连接槽孔、混凝土净量及工程条件";
                            displayedSeconds=-1;
                            PublishProgress(workStage);
                            var checking=nativeGateway(payload,cancel);
                            while(!checking.IsCompleted)
                            {
                                await Task.WhenAny(checking,Task.Delay(250));
                                PublishPreview();
                                PublishBest();
                                if(!checking.IsCompleted)PublishProgress(workStage);
                            }
                            var result=await checking;
                            cancel.ThrowIfCancellationRequested();
                            if((string)result["selection_digest"]!=(string)payload["selection_digest"])throw new InvalidDataException("原生校核返回了其他划分的结果。");
                            WriteAtomic(Path.Combine(bridge,id+".response.json"),new JObject{
                                ["schema"]="easybim-native-exchange-response-v1",["request_id"]=id,["run_id"]=run,["context_digest"]=context,["result"]=result});
                            handled.Add(path);
                        }
                        await Task.Delay(50,cancel);
                    }
                    process.WaitForExit();string errors=await stderr;await stdout;
                    PublishPreview();
                    if(!File.Exists(output))throw new InvalidOperationException("完整求解未返回报告："+errors);
                    var report=JObject.Parse(File.ReadAllText(output,Encoding.UTF8));report["run_directory"]=directory;
                    if(process.ExitCode!=0&&(string)report["execution"]!="failed")throw new InvalidOperationException("完整求解进程异常结束："+errors);
                    reported=true;return report;
                }
                catch(OperationCanceledException) when(File.Exists(checkpointPath)||File.Exists(previewPath))
                {
                    if(!process.HasExited)
                    {
                        process.Kill();
                        await Task.Run(()=>process.WaitForExit());
                    }
                    PublishPreview();
                    var saved=new JObject{["execution"]="completed",["result"]=new JObject{["operation"]=operation}};
                    if(File.Exists(checkpointPath))
                    {
                        saved=JObject.Parse(File.ReadAllText(checkpointPath,Encoding.UTF8));
                        var result=saved["result"];
                        if((string)saved["checkpoint_context_sha256"]!=context||
                            (string)result?["source_fingerprint"]!=(string)source["source_fingerprint"]||
                            (string)result?["input_token"]!=(string)source["input_token"]||
                            (bool?)result?["result"]?["best"]?["engineering"]?["feasible"]!=true)throw;
                    }
                    if(File.Exists(output))
                    {
                        var finished=JObject.Parse(File.ReadAllText(output,Encoding.UTF8));
                        if((string)finished["execution"]=="completed"&&
                            ((bool?)finished["result"]?["result"]?["best"]?["engineering"]?["feasible"]==true||
                             finished["result"]?["geometry_result"]?["groups"] is JArray groups&&groups.Count>0))saved=finished;
                    }
                    if(publishedPreview!=null&&saved["result"]["first_partition_preview"]==null)
                        saved["result"]["first_partition_preview"]=publishedPreview.DeepClone();
                    if(publishedPreviews!=null&&saved["result"]["partition_previews"]==null)
                        saved["result"]["partition_previews"]=publishedPreviews.DeepClone();
                    saved["result"]["status"]="search_interrupted";
                    saved["result"]["automatic_model_writeback"]=false;
                    WriteAtomic(output,saved,File.Exists(output));
                    saved["run_directory"]=directory;
                    reported=true;return saved;
                }
                finally
                {
                    if(!process.HasExited)
                    {
                        File.WriteAllText(Path.Combine(bridge,"cancel"),"cancel",Encoding.ASCII);
                        process.Kill();await Task.Run(()=>process.WaitForExit());
                    }
                    await stdout;await stderr;
                    WriteAtomic(Path.Combine(directory,"run-finished.json"),new JObject{["pid"]=process.Id,["run_id"]=run,
                        ["state"]=cancel.IsCancellationRequested?"canceled":reported?"finished":"failed",["exit_code"]=process.ExitCode});
                }
            }
        }
    }
}
