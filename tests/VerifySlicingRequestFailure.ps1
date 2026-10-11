$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
Add-Type -AssemblyName System.Net.Http
Add-Type -ReferencedAssemblies $pluginTestDll,'System.Net.Http.dll','D:\EasyBIM\CSWADI EasyBIM\EBAPI.dll' -TypeDefinition @'
using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Axisnetextr;
public class RequestFailureHandler : HttpMessageHandler {
 public bool Timeout;
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
  var t = new TaskCompletionSource<HttpResponseMessage>();
  if(Timeout) t.SetCanceled(); else t.SetException(new HttpRequestException("fixture offline"));
  return t.Task;
 }
}
public static class RequestFailureTest {
 public static void Run() {
  var field=typeof(P5C3OnlineAgentAlgorithm).GetField("Http",BindingFlags.NonPublic|BindingFlags.Static);
  var original=(HttpClient)field.GetValue(null);
  if(original.Timeout!=TimeSpan.FromMinutes(10))throw new Exception("Timeout not bounded");
  string path=Path.GetTempFileName();
  File.WriteAllText(path,"{\"graph_sha256\":\"request-failure-fixture\"}");
  try {
   foreach(bool timeout in new[]{false,true}) {
    using(var client=new HttpClient(new RequestFailureHandler{Timeout=timeout})) {
     field.SetValue(null,client);
     var agent=new P5C3OnlineAgentAlgorithm();
     try { agent.PrepareAsync(path,4200).GetAwaiter().GetResult();throw new Exception("Failure accepted"); }
     catch(SlicingServiceUnavailableException ex) {
      if(ex.InnerException==null || agent.IsPrepared)throw new Exception("Missing cause or invalid ready state");
      if(timeout && !(ex.InnerException is TaskCanceledException))throw;
      if(!timeout && !(ex.InnerException is HttpRequestException))throw;
     }
    }
   }
  } finally { field.SetValue(null,original);File.Delete(path); }
 }
}
'@
[RequestFailureTest]::Run()
'PASS offline and timeout are typed batch-stopping errors; failed response never prepares a candidate'
