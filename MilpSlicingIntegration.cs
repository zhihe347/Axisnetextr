using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GuiDB;
using GuiMath;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    internal static class MilpLocalService
    {
        internal const string Protocol="easybim-seam-milp-v1";
        internal const string Url="http://127.0.0.1:18085";
        private static readonly HttpClient Probe=new HttpClient{Timeout=TimeSpan.FromSeconds(3)};
        private static readonly SemaphoreSlim Gate=new SemaphoreSlim(1,1);
        internal static async Task Ensure(CancellationToken token)
        {
            await Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if(await Ready().ConfigureAwait(false))return;
                token.ThrowIfCancellationRequested();
                string python=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@".cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe");
                if(!File.Exists(python)||!File.Exists(@"F:\EasyBIM\services\milp_service.py"))
                    throw new InvalidOperationException("MILP运行环境不完整，请安装本机MILP服务组件。");
                var process=Process.Start(new ProcessStartInfo{FileName=python,Arguments="-B \"F:\\EasyBIM\\services\\milp_service.py\"",
                    WorkingDirectory=@"F:\EasyBIM\services",UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                    RedirectStandardOutput=true,RedirectStandardError=true});
                process.OutputDataReceived+=(s,e)=>{};process.ErrorDataReceived+=(s,e)=>{};
                process.BeginOutputReadLine();process.BeginErrorReadLine();
                for(int i=0;i<30;i++){token.ThrowIfCancellationRequested();if(await Ready().ConfigureAwait(false))return;await Task.Delay(250,token).ConfigureAwait(false);}
                throw new InvalidOperationException("MILP服务启动失败，或18085端口被其他程序占用。");
            }
            finally{Gate.Release();}
        }
        private static async Task<bool> Ready()
        {try{return (string)JObject.Parse(await Probe.GetStringAsync(Url+"/health").ConfigureAwait(false))["protocol"]==Protocol;}catch{return false;}}
        internal static async Task<bool> Cancel(string id)
        {
            if(string.IsNullOrEmpty(id))return true;
            try{using(var r=await Probe.PostAsync(Url+"/cancel/"+id,new StringContent("")).ConfigureAwait(false))
                return r.IsSuccessStatusCode&&(bool?)JObject.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false))["worker_stopped"]==true;}
            catch{return false;}
        }
    }

    public sealed partial class P5C3OnlineAgentAlgorithm
    {
        public const string MilpModeLabel="MILP 接缝协同划分";
        public bool IsMilp {get;set;}
        public SlicingCostProfile MilpProfile {get;set;}
        public JObject MilpReceipt {get;private set;}
        private Dictionary<string,JObject> milpObjects;
        public string MilpSummary {get;private set;}
        public string AlgorithmLabel {get{return IsMilp?MilpModeLabel:ModeLabel;}}
        public Task<bool> CancelActiveAsync(){return IsMilp?MilpLocalService.Cancel(ActiveRequestId):SlicingCancelableService.Cancel(ActiveRequestId);}

        internal async Task PrepareMilpAsync(JArray objects,double wallGap,double slabGap,double maximum)
        {
            if(!IsMilp||IsPrepared)throw new InvalidOperationException("MILP准备状态无效。");
            if(MilpProfile==null)throw new InvalidOperationException("请填写项目成本与施工条件。");
            var input=new JObject{["objects"]=objects,["profile"]=JObject.FromObject(MilpProfile),
                ["settings"]=new JObject{["wall_gap_mm"]=wallGap,["slab_gap_mm"]=slabGap,["max_wall_width_mm"]=maximum,
                    ["candidate_step_mm"]=300,["time_limit_seconds"]=180}};
            string raw=input.ToString(Formatting.None),hash;
            using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(raw))).Replace("-","").ToLowerInvariant();
            await MilpLocalService.Ensure(Cancellation).ConfigureAwait(false);
            Cancellation.ThrowIfCancellationRequested();
            string id=Guid.NewGuid().ToString("N");ActiveRequestId=id;
            var request=new JObject{["protocol"]=MilpLocalService.Protocol,["request_id"]=id,["input_sha256"]=hash,["input_payload"]=raw};
            JObject receipt;
            try
            {
                using(var content=new StringContent(request.ToString(Formatting.None),Encoding.UTF8,"application/json"))
                using(var r=await Http.PostAsync(MilpLocalService.Url+"/solve",content,Cancellation).ConfigureAwait(false))
                {
                    receipt=JObject.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if(!r.IsSuccessStatusCode)throw new InvalidOperationException(((string)receipt["error"]??"MILP服务未返回可用方案。")
                        +"\n\n完整诊断："+(string)receipt["audit_path"]);
                }
            }
            catch(TaskCanceledException ex)
            {
                await MilpLocalService.Cancel(id).ConfigureAwait(false);
                if(Cancellation.IsCancellationRequested)throw new OperationCanceledException(Cancellation);
                throw new SlicingServiceUnavailableException("MILP请求超时，已请求停止对应计算。",ex);
            }
            catch(HttpRequestException ex){await MilpLocalService.Cancel(id).ConfigureAwait(false);throw new SlicingServiceUnavailableException("无法连接本机MILP服务。",ex);}
            Cancellation.ThrowIfCancellationRequested();
            if((string)receipt["protocol"]!=MilpLocalService.Protocol||(string)receipt["request_id"]!=id||(string)receipt["input_sha256"]!=hash)
                throw new InvalidDataException("MILP返回结果与当前输入不一致，已拒绝。");
            milpObjects=objects.Cast<JObject>().ToDictionary(o=>(string)o["id"],o=>(JObject)o.DeepClone());
            var cuts=receipt["result"]?["cuts"] as JObject;
            if(cuts==null||!new HashSet<string>(cuts.Properties().Select(v=>v.Name)).SetEquals(milpObjects.Keys))
                throw new InvalidDataException("MILP结果的墙段/板区清单不完整。");
            foreach(var entry in milpObjects)
            {
                double length=(double)entry.Value["length"];
                var values=((JArray)cuts[entry.Key]).Values<double>().ToList();
                if(values.Any(v=>double.IsNaN(v)||double.IsInfinity(v)||v<=0||v>=length)||!values.SequenceEqual(values.Distinct().OrderBy(v=>v)))
                    throw new InvalidDataException("MILP接缝坐标无效："+entry.Key);
                if((string)entry.Value["kind"]=="wall"){_wallCuts[entry.Key]=values;_wallLengths[entry.Key]=length;}
                else{if(values.Count==0)throw new InvalidDataException("MILP返回了整板方案。");_slabCuts[entry.Key]=values;_slabLengths[entry.Key]=length;}
            }
            foreach(JArray pair in (JArray)receipt["vertical_pairs"])_verticalPairs.Add(Tuple.Create((string)pair[0],(string)pair[1]));
            MilpReceipt=receipt;CorrelationId=id;IsPrepared=true;
            string status=(bool?)receipt["result"]?["optimal"]==true?"有限候选域内分层最优":"限时可行方案，未证明分层最优";
            MilpSummary="MILP："+status+"；优化口径费用 "+((decimal)receipt["result"]["cost_cents"]/100m).ToString("N2")+" 元。\n"
                +"整墙同侧、中心线严格重合；上下层允许共有边界间1:1/1:2/2:1。\n"
                +"优化范围："+(string)receipt["objective_scope"]+"。\n"
                +"最终节点连接费用在方案生成后另外复算，完整费用不宣称MILP全局最优。\n"
                +"重量口径："+(string)receipt["weight_basis"]+"。\n审计文件："+(string)receipt["audit_path"];
            var shortPanels=receipt["short_panel_warnings"] as JArray;
            if(shortPanels!=null&&shortPanels.Count>0){
                MilpSummary+="\n注意：900 mm 常规方案无解，已采用800 mm下限例外，共 "+shortPanels.Count+" 块短墙板（按缝中心线分格计）。";
                foreach(JObject panel in shortPanels)MilpSummary+="\n原墙 "+(string)panel["wall_id"]+"，标高 "+(string)panel["elevation_mm"]+" mm：分格 "+(string)panel["grid_width_mm"]+" mm，扣缝净长 "+(string)panel["net_width_mm"]+" mm；请复核。";
            }
        }

        // Verify generated geometry, not just the solver's cut lists, before preview/apply.
        internal void ValidateMilpMaterialization(IEnumerable<DbElement> elements,double wallGap,double slabGap)
        {
            var remaining=elements.Where(e=>e is EbWallPanel||e is EbSlab).ToList();
            const double eps=0.00001;
            foreach(JObject part in (JArray)MilpReceipt["result"]["pieces"])
            {
                var o=milpObjects[(string)part["id"]];bool wall=(string)o["kind"]=="wall";
                double a=(double)part["a"],b=(double)part["b"],length=(double)o["length"],gap=wall?wallGap:slabGap;
                double left=a+(a>0?gap/2:0),right=b-(b<length-eps?gap/2:0);
                double ox=(double)o["origin"][0],oy=(double)o["origin"][1],dx=(double)o["axis"][0],dy=(double)o["axis"][1];
                double elev=(double)o["elevation"],thick=(double)o["thickness"],span=(double)o["span"];
                Func<DbPt,double,double,bool> at=(pt,x,y)=>Math.Abs(pt.X-x)<=eps&&Math.Abs(pt.Y-y)<=eps;
                int found=remaining.FindIndex(e=>{
                    if(wall){var w=e as EbWallPanel;return w!=null&&Math.Abs(w.BotBaseElev-elev)<=eps&&Math.Abs(w.TopBaseElev-elev-span)<=eps&&Math.Abs(w.Thickness-thick)<=eps
                        &&at(w.ConPts[0],ox+dx*left,oy+dy*left)&&at(w.ConPts[1],ox+dx*right,oy+dy*right);}
                    var slab=e as EbSlab;if(slab==null||Math.Abs(slab.Elevation-elev)>eps||Math.Abs(slab.Thickness-thick)>eps||slab.ConPts.Count<4)return false;
                    double sx=(double)o["span_vector"][0]*span,sy=(double)o["span_vector"][1]*span;
                    return at(slab.ConPts[0],ox+dx*left,oy+dy*left)&&at(slab.ConPts[1],ox+dx*right,oy+dy*right)
                        &&at(slab.ConPts[2],ox+dx*right+sx,oy+dy*right+sy)&&at(slab.ConPts[3],ox+dx*left+sx,oy+dy*left+sy);
                });
                if(found<0)throw new InvalidDataException("MILP生成后几何与求解结果不一致，拒绝应用："+(string)part["id"]);
                remaining.RemoveAt(found);
            }
            if(remaining.Count!=0)throw new InvalidDataException("MILP生成了求解清单以外的墙板或楼板，拒绝应用。");
        }

        internal List<double> GetMilpSegmentCuts(string uid,double length,double maximum)
        {
            if(!IsMilp||!IsPrepared||!_wallCuts.ContainsKey(uid))throw new InvalidOperationException("MILP缺少墙段结果："+uid);
            if(Math.Abs(_wallLengths[uid]-length)>0.00001)throw new InvalidOperationException("节点处理后墙长已变化，请重新求解。");
            var bounds=new List<double>{0};bounds.AddRange(_wallCuts[uid]);bounds.Add(length);
            double minimum=(double?)MilpReceipt?["minimum_wall_grid_mm"]??900;
            if(minimum!=800&&minimum!=900)throw new InvalidDataException("MILP最小分格长度无效。");
            for(int i=1;i<bounds.Count;i++)if(bounds[i]-bounds[i-1]<minimum-0.00001||bounds[i]-bounds[i-1]>maximum+0.00001)
                throw new InvalidOperationException("MILP墙板分格尺寸未通过本地复核。");
            return bounds;
        }
    }

    public partial class Cmd_06_ModularSlicing
    {
        public partial class ModularSlicingPipeline
        {
            private async Task PrepareMilpModel(P5C3OnlineAgentAlgorithm agent,List<WallPass1Result> walls,List<EbSlab> slabs,List<EbWallHole> holes,double wallGap,double slabGap,double maximum)
            {
                var objects=new JArray();
                foreach(var w in walls)
                {
                    var openings=new JArray();
                    foreach(var h in holes.Where(h=>OpeningBelongsToWall(h,w.Wall)))
                    {
                        var center=new DbPt((h.ConPts[0].X+h.ConPts[1].X)/2,(h.ConPts[0].Y+h.ConPts[1].Y)/2,h.ConPts[0].Z);
                        double pos=ProjectLength(w.PhysStart,w.WallDir,center);
                        openings.Add(new JObject{["start"]=pos-h.OpeningWidth/2,["end"]=pos+h.OpeningWidth/2,
                            ["bottom"]=h.SillHeight,["top"]=h.SillHeight+h.OpeningHeight});
                    }
                    var c=w.Construction;
                    var supportStart=GetAxisStart(w.Wall);var supportEnd=GetAxisEnd(w.Wall);
                    string construction=JObject.FromObject(new{w.OrigMacroWall.MaterialStrength,c.HasNotch,c.NotchSide,c.LapWidth,c.LapDepth,c.HasRabbet,c.RabbetTopWidth,c.RabbetBottomWidth,c.RabbetDepth,
                        c.HasBottomRabbet,c.BottomRabbetTopWidth,c.BottomRabbetBottomWidth,c.BottomRabbetDepth,c.HasParapetWall,c.ParapetWallHeight}).ToString(Formatting.None);
                    objects.Add(new JObject{["id"]=w.Wall.UniqueId,["parent_id"]=w.OrigMacroWallId,["kind"]="wall",
                        ["origin"]=new JArray(w.PhysStart.X,w.PhysStart.Y),["axis"]=new JArray(w.WallDir.X,w.WallDir.Y),
                        ["length"]=w.PhysLen,["span"]=c.TopBaseElev-w.Wall.BotBaseElev,["thickness"]=w.Wall.Thickness,
                        ["support_axis_start"]=new JArray(supportStart.X,supportStart.Y),
                        ["support_axis_end"]=new JArray(supportEnd.X,supportEnd.Y),
                        ["elevation"]=w.Wall.BotBaseElev,["top_elevation"]=c.TopBaseElev,
                        ["transport_height_mm"]=c.TopBaseElev-w.Wall.BotBaseElev+(c.HasParapetWall?c.ParapetWallHeight:0)+(c.HasBottomRabbet?c.BottomRabbetDepth:0),
                        ["support_vertical_allowance"]=Math.Max(c.LapDepth,1),["holes"]=openings,["construction"]=construction});
                }
                foreach(var s in slabs)
                {
                    if(s.ConPts.Count<4)throw new InvalidOperationException("MILP需要完整矩形板区："+s.UniqueId);
                    var p=s.ConPts;double d01=GMath.Distance2D(p[0],p[1]),d12=GMath.Distance2D(p[1],p[2]);
                    bool first=ArrangementEngine.SplitAlongFirstEdge(p[0].X,p[0].Y,p[1].X,p[1].Y,s.LayoutSpanDirection,d01>d12);
                    var a=first?p[0]:p[1];var b=first?p[1]:p[2];var d=first?p[3]:p[0];var opposite=first?p[2]:p[3];
                    var axis=GetDir(a,b);var span=GetDir(a,d);
                    if(Math.Abs(axis.X*span.X+axis.Y*span.Y)>0.00001||GMath.Distance2D(new DbPt(b.X+d.X-a.X,b.Y+d.Y-a.Y,0),opposite)>0.00001)
                        throw new InvalidOperationException("MILP暂不支持非矩形板区："+s.UniqueId);
                    objects.Add(new JObject{["id"]=s.UniqueId,["parent_id"]=s.UniqueId,["kind"]="slab",
                        ["origin"]=new JArray(a.X,a.Y),["axis"]=new JArray(axis.X,axis.Y),["span_vector"]=new JArray(span.X,span.Y),
                        ["length"]=GMath.Distance2D(a,b),["span"]=GMath.Distance2D(a,d),["thickness"]=s.Thickness,["elevation"]=s.Elevation,
                        ["holes"]=new JArray(),["construction"]=s.MaterialStrength.ToString()});
                }
                await agent.PrepareMilpAsync(objects,wallGap,slabGap,maximum);
            }
        }
    }
}
