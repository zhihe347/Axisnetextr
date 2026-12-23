using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Axisnetextr
{
    internal static class SlicingCancelableService
    {
        internal const string BaseUrl="http://127.0.0.1:18084";
        private static readonly HttpClient Probe=new HttpClient{Timeout=TimeSpan.FromSeconds(3)};
        private static readonly SemaphoreSlim Gate=new SemaphoreSlim(1,1);
        private static async Task<bool> Ready(){try{return (await Probe.GetStringAsync(BaseUrl+"/health").ConfigureAwait(false)).Contains("easybim-cancel-v1");}catch{return false;}}
        internal static async Task Ensure(CancellationToken token)
        {
            await Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if(await Ready().ConfigureAwait(false))return;
                token.ThrowIfCancellationRequested();
                var process=Process.Start(new ProcessStartInfo{FileName=@"C:\Users\PC\AppData\Local\Programs\Python\Python314\python.exe",Arguments="-B \"F:\\EasyBIM\\services\\cancellable_slicing.py\"",WorkingDirectory=@"F:\EasyBIM",UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true});
                process.OutputDataReceived+=(s,e)=>{};process.ErrorDataReceived+=(s,e)=>{};process.BeginOutputReadLine();process.BeginErrorReadLine();
                for(int i=0;i<30;i++){token.ThrowIfCancellationRequested();if(await Ready().ConfigureAwait(false))return;await Task.Delay(300,token).ConfigureAwait(false);}
                throw new InvalidOperationException("可停止求解服务未能启动，请检查本机Python运行环境。");
            }
            finally{Gate.Release();}
        }
        internal static async Task<bool> Cancel(string id)
        {
            if(string.IsNullOrEmpty(id))return true;
            try{using(var response=await Probe.PostAsync(BaseUrl+"/api/p5c3/cancel/"+id,new StringContent("")).ConfigureAwait(false)){return response.IsSuccessStatusCode&&(await response.Content.ReadAsStringAsync().ConfigureAwait(false)).Contains("\"worker_stopped\":true");}}
            catch{return false;}
        }
    }
}
