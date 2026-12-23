using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GuiDB;

namespace Axisnetextr
{
    public sealed class SlicingPerformance
    {
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly List<string> lines=new List<string>();
        private long start;
        private string stage;
        public Action<string> Progress { get; set; }
        public void Begin(string name)
        {
            End();stage=name;start=clock.ElapsedMilliseconds;Progress?.Invoke(name);
        }
        public void End()
        {
            if(stage==null)return;
            lines.Add(stage+"："+((clock.ElapsedMilliseconds-start)/1000.0).ToString("0.00")+" 秒");stage=null;
        }
        public override string ToString(){End();return "分阶段耗时（校验请求可能与墙板生成重叠）：\n"+string.Join("\n",lines)+"\n本候选总耗时："+(clock.ElapsedMilliseconds/1000.0).ToString("0.00")+" 秒";}
    }

    // Only DTO-based P1 HTTP validation runs concurrently. No native model objects enter this queue.
    public sealed class SlicingValidationQueue
    {
        private readonly SemaphoreSlim slots=new SemaphoreSlim(2,2);
        private readonly List<Task<string>> pending=new List<Task<string>>();
        public void Add(Func<Task<P1ValidationArtifact>> validate){pending.Add(Run(validate));}
        private async Task<string> Run(Func<Task<P1ValidationArtifact>> validate)
        {
            await slots.WaitAsync().ConfigureAwait(false);
            try {var result=await validate().ConfigureAwait(false);return result.IsFeasible?null:"P1 校验未通过，AuditId="+result.AuditId;}
            catch(Exception ex){return "P1 校验失败："+ex.Message;}
            finally{slots.Release();}
        }
        public async Task CompleteAsync(CancellationToken cancellation=default(CancellationToken))
        {
            var tasks=pending.ToArray();pending.Clear();
            var all=Task.WhenAll(tasks);
            var signal=new TaskCompletionSource<bool>();
            using(cancellation.Register(()=>signal.TrySetResult(true)))
            {if(await Task.WhenAny(all,signal.Task).ConfigureAwait(false)!=all)cancellation.ThrowIfCancellationRequested();}
            cancellation.ThrowIfCancellationRequested();
            var failures=(await all.ConfigureAwait(false)).Where(s=>s!=null).ToList();
            if(failures.Count>0)throw new InvalidOperationException(string.Join("\n",failures));
        }
    }

    public partial class Cmd_06_ModularSlicing
    {
        // Lifetime: one Generate click. Reuse requires the same verified model token;
        // original elements remain read-only, candidate geometry is always independently created.
        public sealed class SlicingBatchPreparation
        {
            public string InputToken { get; private set; }
            internal List<EbWallPanel> Walls;
            internal List<EbSlab> Slabs;
            internal List<EbWallHole> Holes;
            internal List<DbElement> Axes;
            internal Dictionary<DbElement,string> Views;
            internal List<WallStack> Stacks;
            internal BuildingCoordinationGraphAudit.Result Graph;
            internal readonly Dictionary<string,List<double>[]> OpeningPaths=new Dictionary<string,List<double>[]>();
            public void RequireToken(string token)
            {
                if(string.IsNullOrEmpty(token))throw new InvalidOperationException("缺少模型输入标识，不能复用准备数据。");
                if(InputToken!=null&&InputToken!=token)throw new InvalidOperationException("模型已经变化，请重新生成候选。");
                InputToken=token;
            }
        }
        public partial class ModularSlicingPipeline
        {
            public SlicingBatchPreparation BatchPreparation { get; set; }
            public SlicingPerformance Performance { get; set; }
            public CancellationToken Cancellation {get;set;}
            public SlicingValidationQueue ValidationQueue { get; set; }
            private void Stage(string name){Cancellation.ThrowIfCancellationRequested();Performance?.Begin(name);}
        }
    }
}
