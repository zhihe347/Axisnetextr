using EBAPI.Core;
using GuiDB;
using Microsoft.Win32;
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Files=System.IO.Path;

namespace Axisnetextr
{
    public partial class PlugIn_ScanCompare : Window
    {
        public static PlugIn_ScanCompare _inst;
        private readonly UserInterface ui;
        private readonly Document doc;
        private ScanMeshData scan,reference;
        private string path;
        private int sampleLimit;
        private CancellationTokenSource pending;
        internal bool IsDocument(Document other)=>ReferenceEquals(doc,other);

        public PlugIn_ScanCompare(ExternalCommandData data)
        {
            InitializeComponent();
            WorkflowUi.Apply(this);
            ui=data?.UI;
            doc=data?.Document;
            if(Application.Current!=null)Owner=Application.Current.MainWindow;
            WorkflowUi.Icon(btnLoad,"open");WorkflowUi.Icon(btnExportBim,"cube");
            WorkflowUi.Icon(btnImportBim,"open");WorkflowUi.Icon(btnCompare,"compare");WorkflowUi.Primary(btnCompare);
            txtMaxFaces.TextChanged+=(s,e)=>RefreshAction();
            txtDevMax.TextChanged+=(s,e)=>RefreshAction();
            RefreshAction();
            _inst=this;
        }
        private void Status(string text,bool failed=false)
        {
            txtStatus.Text=text;txtStatus.ToolTip=text;
            txtStatus.Foreground=failed?Brushes.Firebrick:Brushes.DarkSlateGray;
        }
        private bool ReadLimit(out int n)=>int.TryParse(txtMaxFaces.Text,NumberStyles.Integer,CultureInfo.CurrentCulture,out n)&&n>0;
        private bool ReadScale(out double scale)=>double.TryParse(txtDevMax.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out scale)&&
            scale>0&&!double.IsInfinity(scale);
        private void RefreshAction()
        {
            bool idle=pending==null;
            inputs.IsEnabled=idle;
            btnClose.Content=idle?"关闭":"停止";
            string reason=!ReadLimit(out int n)?"采样上限应为正整数。":
                !ReadScale(out double d)?"色标上限应大于 0。":
                scan==null?"选择扫描文件。":n!=sampleLimit?"采样上限已改变，请重新读取扫描文件。":
                reference==null?"选择参考模型。":null;
            btnCompare.IsEnabled=idle&&reason==null;
            if(idle) Status(reason??"数据已就绪。");
        }
        private async Task Run(string phase,Func<CancellationToken,Task<string>> action)
        {
            if(pending!=null)return;
            var current=new CancellationTokenSource();
            pending=current;RefreshAction();Status(phase);
            string result;
            bool failed=false;
            try { result=await action(current.Token); }
            catch(OperationCanceledException){ result="操作已停止。"; }
            catch(Exception error){ result=error.GetBaseException().Message;failed=true; }
            finally { pending=null;current.Dispose(); }
            RefreshAction();
            Status(result,failed);
        }
        private static string Choose(Window owner,string title,string filter)
        {
            var picker=new OpenFileDialog{Title=title,Filter=filter,CheckFileExists=true,Multiselect=false};
            return picker.ShowDialog(owner)==true?picker.FileName:null;
        }
        private async void Load_Click(object sender,RoutedEventArgs e)
        {
            if(!ReadLimit(out int limit)){Status("采样上限应为正整数。",true);return;}
            string file=Choose(this,"选择扫描文件","扫描文件|*.pj3;*.stl;*.obj");
            if(file==null)return;
            scan=null;path=null;txtStlInfo.Text="";txtStlPath.Text=Files.GetFileName(file);txtStlPath.ToolTip=file;
            await Run("读取扫描数据…",async token=>{
                var data=new ScanMeshData();
                bool ok=await Task.Run(()=>data.LoadFile(file,limit,token),token);
                token.ThrowIfCancellationRequested();
                if(!ok || data.Vertices.Count==0)throw new InvalidDataException("没有读到有效扫描点，请核对文件。");
                scan=data;path=file;sampleLimit=limit;
                txtStlInfo.Text=data.Triangles.Count>0 ?
                    (data.Triangles.Count/3).ToString("N0")+" 个采样三角面" :
                    (data.Vertices.Count/3).ToString("N0")+" 个采样点";
                return reference==null?"选择参考模型。":"扫描数据已更新。";
            });
        }
        private void ReferenceReady(ScanMeshData data,string label)
        {
            if(data?.Triangles==null||data.Triangles.Count<3||data.Vertices.Count<9)
                throw new InvalidDataException("参考模型没有可用于测距的三角面。");
            reference=data;
            txtBimInfo.Text=label+"    "+(reference.Triangles.Count/3).ToString("N0")+" 面";
        }
        private void Current_Click(object sender,RoutedEventArgs e)
        {
            if(ui==null||doc==null){Status("请先打开模型。",true);return;}
            reference=null;txtBimInfo.Text="";RefreshAction();Status("读取墙板和楼板…");
            try
            {
                ui.RunInMainThread(()=>{
                    try
                    {
                        var exporter=new BimModelExporter();
                        exporter.ExportFromDocument(doc);
                        ReferenceReady(new ScanMeshData{Vertices=exporter.Vertices,Triangles=exporter.Triangles},
                            "当前模型    "+exporter.ElementCount+" 件");
                        RefreshAction();
                    }
                    catch(Exception error){Status(error.Message,true);}
                });
            }
            catch(Exception error){Status(error.Message,true);}
        }
        private async void Reference_Click(object sender,RoutedEventArgs e)
        {
            string file=Choose(this,"选择参考模型","参考模型|*.ifc;*.stl;*.obj");
            if(file==null)return;
            reference=null;txtBimInfo.Text="";
            await Run("读取参考模型…",async token=>{
                string label=Files.GetFileName(file);
                var data=await Task.Run(()=>{
                    if(string.Equals(Files.GetExtension(file),".ifc",StringComparison.OrdinalIgnoreCase))
                    {
                        var parser=new IfcGeometryParser();
                        if(parser.LoadIfc(file,int.MaxValue,token))
                        {
                            label+="    "+parser.UnitNote;
                            return new ScanMeshData{Vertices=parser.Vertices,Triangles=parser.Triangles};
                        }
                    }
                    else
                    {
                        var mesh=new ScanMeshData();
                        if(mesh.LoadFile(file,int.MaxValue,token))return mesh;
                    }
                    throw new InvalidDataException("参考文件中没有可读取的表面。");
                },token);
                token.ThrowIfCancellationRequested();
                ReferenceReady(data,label);
                return scan==null?"选择扫描文件。":"参考模型已更新。";
            });
        }
        private async void Compare_Click(object sender,RoutedEventArgs e)
        {
            if(!btnCompare.IsEnabled || !ReadScale(out double limit))return;
            bool yUp=axis.SelectedIndex==1;
            double factor=units.SelectedIndex==1?1000:units.SelectedIndex==2?10:1;
            var dialog=new SaveFileDialog{Title="保存偏差图",InitialDirectory=Files.GetDirectoryName(path),
                FileName=Files.GetFileNameWithoutExtension(path)+"_偏差图.html",AddExtension=true,Filter="离线网页|*.html",DefaultExt=".html"};
            if(dialog.ShowDialog(this)!=true)return;
            string target=dialog.FileName;
            await Run("计算点到表面的距离…",async token=>{
                await Task.Run(()=>{
                    var template=LoadTemplate();
                    string output=ScanDistance.Report(scan,reference,limit,yUp,factor,template,token);
                    string temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        File.WriteAllText(temp,output,new UTF8Encoding(false));
                        token.ThrowIfCancellationRequested();
                        if(File.Exists(target))File.Replace(temp,target,null);
                        else File.Move(temp,target);
                    }
                    finally { if(File.Exists(temp))File.Delete(temp); }
                },token);
                if(IsVisible && !token.IsCancellationRequested)
                    try{System.Diagnostics.Process.Start(target);}catch{return "已保存。"+target;}
                return "已保存 "+Files.GetFileName(target);
            });
        }
        private static string LoadTemplate()
        {
            using(var stream=typeof(PlugIn_ScanCompare).Assembly.GetManifestResourceStream("Axisnetextr.CompareTemplate.html"))
            {
                if(stream==null)throw new InvalidDataException("未安装扫描报告模板。");
                using(var reader=new StreamReader(stream,Encoding.UTF8))return reader.ReadToEnd();
            }
        }
        private void Close_Click(object sender,RoutedEventArgs e){if(pending!=null)pending.Cancel();else Close();}
        protected override void OnClosed(EventArgs e)
        { pending?.Cancel();if(ReferenceEquals(_inst,this))_inst=null;base.OnClosed(e); }
    }
}
