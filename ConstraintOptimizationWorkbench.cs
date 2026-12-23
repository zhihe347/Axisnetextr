using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rectangle=System.Windows.Shapes.Rectangle;
using System.Linq;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    [CommandType("Complex", "06A. 约束优化工作台")]
    public sealed class Cmd_ConstraintOptimizationWorkbench:IExternalCommand
    {
        public Result Execute(ExternalCommandData data)
        {data.UI.RunInMainThread(()=>WorkflowWindows.Open(data.Document,()=>new ConstraintOptimizationWorkbench(data.Document,()=>data.UI.RedrawAllViews())));return Result.Succeeded;}
    }
    public sealed partial class ConstraintOptimizationWorkbench:Window
    {
        private readonly Document document;
        private readonly Action redraw;
        private SlicingCostProfile profile=new SlicingCostProfile();
        private JObject source;
        private readonly DataGrid model=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false};
        private readonly DataGrid candidates=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false};
        private readonly Canvas preview=new Canvas{Background=Brushes.White,MinHeight=240,ClipToBounds=true};
        private readonly TextBlock previewLabel=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
        private JObject lastReport;
        private sealed class CandidateRow
        {
            public string Region{get;set;}public string Id{get;set;}public int Panels{get;set;}public int Exceptions{get;set;}
            public double SeamMm{get;set;}public JObject Data;
        }
        private readonly TextBox output=new TextBox{IsReadOnly=true,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        private readonly TextBlock summary=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
        private readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
        private readonly Button run=new Button{Content="几何划分检查",IsEnabled=false,Margin=new Thickness(4),Padding=new Thickness(12,6,12,6)};
        private readonly Button cancel=new Button{Content="停止计算",IsEnabled=false,Margin=new Thickness(4),Padding=new Thickness(12,6,12,6)};
        private readonly Button applyModel=new Button{Content="仅应用几何（待工程校核）",IsEnabled=false,Margin=new Thickness(4),Padding=new Thickness(12,6,12,6)};
        private readonly TabControl tabs=new TabControl();
        private Process worker;
        private bool stopping;
        private readonly string serviceRoot;
        public ConstraintOptimizationWorkbench(Document currentDocument):this(currentDocument,null){}
        public ConstraintOptimizationWorkbench(Document currentDocument,Action redrawViews)
        {
            document=currentDocument;redraw=redrawViews;Title="约束优化工作台";Width=1120;Height=780;MinWidth=850;MinHeight=560;WorkflowUi.Apply(this);
            serviceRoot=CompleteConstraintRunner.ServiceRoot();
            LoadConfirmedConditions();
            var root=new DockPanel{Margin=new Thickness(16),Background=Brushes.White};Content=root;
            var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            header.Children.Add(new TextBlock{Text="模型划分与约束优化",FontSize=24,FontWeight=FontWeights.SemiBold});
            header.Children.Add(new TextBlock{Text="直接读取前面步骤生成的当前模型，核对条件后由程序生成划分候选。无需导入计算文件。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
            var actions=new WrapPanel();header.Children.Add(actions);
            Add(actions,"重新读取当前模型",RefreshModel);
            Add(actions,"项目参数",()=>{if(IsWorking)return;JObject reviewSource=null;try{if(document!=null){reviewSource=CompleteConstraintSourceCapture.Capture(document,true,profile);CompleteSupportContext.RestoreAndStore(reviewSource,Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\complete-support-context")),profile.WallSlabInstallationGapMm,profile);}}catch(Exception error){status.Text="辅助支承数据暂未读取："+error.Message;}var window=new SlicingCostSettingsWindow(profile,true,reviewSource){Owner=this};WorkflowWindows.ShowEditor(this,window,()=>{profile=window.Profile;SaveProjectConditions();RefreshModel();});});
            actions.Children.Add(run);actions.Children.Add(cancel);
            AddCompleteActions(actions);
            actions.Children.Add(applyModel);applyModel.Click+=(s,e)=>ApplyToModel();
            Add(actions,"导出计算报告",()=>{if(lastReport==null)return;var dialog=new SaveFileDialog{Filter="计算报告 (*.json)|*.json",FileName="模型候选报告.json"};if(dialog.ShowDialog(this)==true)File.WriteAllText(dialog.FileName,lastReport.ToString(),new UTF8Encoding(false));});
            header.Children.Add(summary);header.Children.Add(status);
            foreach(var spec in new[]{new[]{"楼层","FloorName"},new[]{"类别","Kind"},new[]{"模型构件","Id"},new[]{"核对说明","Hint"}})
                model.Columns.Add(new DataGridTextColumn{Header=spec[0],Binding=new System.Windows.Data.Binding(spec[1]),MinWidth=120,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
            foreach(var spec in new[]{new[]{"模型区域","Region"},new[]{"候选编号","Id"},new[]{"构件数","Panels"},new[]{"模数例外","Exceptions"},new[]{"接缝长度 mm","SeamMm"}})
                candidates.Columns.Add(new DataGridTextColumn{Header=spec[0],Binding=new System.Windows.Data.Binding(spec[1]),MinWidth=130,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
            var candidateView=new Grid();candidateView.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});candidateView.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            candidateView.Children.Add(candidates);var drawing=new DockPanel();Grid.SetRow(drawing,1);candidateView.Children.Add(drawing);DockPanel.SetDock(previewLabel,Dock.Top);drawing.Children.Add(previewLabel);drawing.Children.Add(preview);
            candidates.SelectionChanged+=(s,e)=>DrawCandidate();preview.SizeChanged+=(s,e)=>DrawCandidate();
            tabs.Items.Add(new TabItem{Header="当前模型",Content=model});tabs.Items.Add(new TabItem{Header="划分候选",Content=candidateView});tabs.Items.Add(new TabItem{Header="问题与计算报告",Content=output});root.Children.Add(tabs);
            tabs.Items.Add(new TabItem{Header="完整方案比较",Content=CompleteSolutionsView()});
            run.Click+=async(s,e)=>await RunFromModel();
            cancel.Click+=(s,e)=>{stopping=true;completeCancellation?.Cancel();try{if(worker!=null&&!worker.HasExited)worker.Kill();}catch(Exception ex){status.Text=ex.Message;}};
            Loaded+=(s,e)=>RefreshModel();Closing+=(s,e)=>{if(IsWorking){e.Cancel=true;status.Text="请先停止当前计算，再关闭窗口。";}};
            if(document==null){summary.Text="未连接EasyBIM工程。";status.Text="请从已生成建筑模型的工程中打开此工作台。";}
        }
        private void LoadConfirmedConditions()
        {
            string path=Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\phase-two-project\confirmed-construction.json"));if(!File.Exists(path))return;
            var v=JObject.Parse(File.ReadAllText(path,Encoding.UTF8));
            profile.PhaseTwoWallVerticalGapMm=(decimal?)v["PhaseTwoWallVerticalGapMm"];profile.PhaseTwoWallHorizontalGapMm=(decimal?)v["PhaseTwoWallHorizontalGapMm"];
            profile.PhaseTwoSlabGapMm=(decimal?)v["PhaseTwoSlabGapMm"];profile.WallSlabInstallationGapMm=(decimal?)v["WallSlabInstallationGapMm"];
        }
        private static void Add(Panel panel,string label,Action action)
        {var b=new Button{Content=label,Margin=new Thickness(4),Padding=new Thickness(12,6,12,6)};b.Click+=(s,e)=>{try{action();}catch(Exception ex){MessageBox.Show(ex.Message,"约束工作台");}};panel.Children.Add(b);}
        private void RefreshModel()
        {
            if(IsWorking)return;source=null;lastReport=null;run.IsEnabled=false;applyModel.IsEnabled=false;candidates.ItemsSource=null;preview.Children.Clear();output.Clear();
            ResetCompleteResult();
            if(document==null){status.Text="未连接工程，无法读取模型。";return;}
            try
            {
                source=PhaseTwoSourceCapture.Capture(document,true,profile);model.ItemsSource=source["source_elements"].ToObject<LayoutInputElement[]>();var c=source["counts"];
                string saved=ConditionsPath();
                if(File.Exists(saved))
                {
                    var stored=Newtonsoft.Json.JsonConvert.DeserializeObject<SlicingCostProfile>(File.ReadAllText(saved,Encoding.UTF8));
                    if(stored==null)throw new InvalidOperationException("项目参数存档无效，请重新保存参数。");
                    profile=stored;source=PhaseTwoSourceCapture.Capture(document,true,profile);
                }
                int restored=0;
                try{restored=ConstraintSupportContext.RestoreAndStore(source,Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\constraint-support-context")),Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\constraint-workbench")),profile.WallSlabInstallationGapMm);}
                catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException||ex is Newtonsoft.Json.JsonException)
                {source["support_context_cache_note"]=ex.Message;}
                summary.Text="已读取当前模型：墙体 "+c["walls"]+"，楼板 "+c["slabs"]+"，洞口 "+c["openings"]+"。";
                status.Text="模型来自前序布置结果。上下层墙板水平缝沿用模型标高。墙板竖缝 "+profile.PhaseTwoWallVerticalGapMm+" mm，楼板拼缝 "+profile.PhaseTwoSlabGapMm+" mm，搭接安装预留 "+profile.WallSlabInstallationGapMm+" mm。";
                if(restored>0)status.Text+=" 已恢复同一模型此前保存的 "+restored+" 块楼板支承关系；校核状态保持原记录。";
                run.IsEnabled=(int)c["walls"]+(int)c["slabs"]>0;
                UpdateCompleteEnabled();
            }
            catch(Exception ex){source=null;run.IsEnabled=false;model.ItemsSource=null;summary.Text="当前模型尚未读取成功。";status.Text=ex.Message;}
        }
        private string ConditionsPath()
        {
            string key=(string)source?["source_fingerprint"];
            if(string.IsNullOrEmpty(key)||key.Any(ch=>!Uri.IsHexDigit(ch)))throw new InvalidOperationException("缺少有效的模型指纹。");
            return Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\constraint-project-settings",key+".json"));
        }
        private void SaveProjectConditions()
        {
            if(source==null)return;string path=ConditionsPath();Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,Newtonsoft.Json.JsonConvert.SerializeObject(profile,Newtonsoft.Json.Formatting.Indented),new UTF8Encoding(false));
        }
        private async Task RunFromModel()
        {if(IsWorking)return;RefreshModel();if(source!=null)await RunPreparation(source);}
        private async Task RunPreparation(JObject captured)
        {
            applyModel.IsEnabled=false;
            try
            {
                var request=new JObject{["command"]="prepare_model",["input"]=captured,["time_limit_seconds"]=JValue.CreateNull(),
                    ["generation_settings"]=new JObject{["coordinate_tolerance_mm"]=0.000001,["area_tolerance_mm2"]=0.000001,["representation"]="path_graph"}};
                string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);if(string.IsNullOrWhiteSpace(home))home=Environment.GetEnvironmentVariable("USERPROFILE");
                if(string.IsNullOrWhiteSpace(home))throw new InvalidOperationException("无法定位Python环境。");
                string python=Path.Combine(home,@".cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe"),script=Path.Combine(serviceRoot,"constraint_workflow.py");
                if(!File.Exists(python)||!File.Exists(script))throw new FileNotFoundException("计算运行环境缺失。");
                string dir=Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\constraint-workbench",Guid.NewGuid().ToString("N")));Directory.CreateDirectory(dir);
                string src=Path.Combine(dir,"model.json"),target=Path.Combine(dir,"result.json");File.WriteAllText(src,request.ToString(),new UTF8Encoding(false));
                worker=new Process{StartInfo=new ProcessStartInfo(python,"-B \""+script+"\" \""+src+"\" \""+target+"\""){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=serviceRoot,RedirectStandardOutput=true,RedirectStandardError=true}};
                stopping=false;run.IsEnabled=false;cancel.IsEnabled=true;status.Text="正在按当前模型构建完整分缝路径图并联合求解，不预设候选数量上限；可随时停止…";
                worker.Start();var stdout=worker.StandardOutput.ReadToEndAsync();var stderr=worker.StandardError.ReadToEndAsync();await Task.Run(()=>worker.WaitForExit());string error=await stderr;await stdout;
                if(stopping){status.Text="已停止，未修改模型。";return;}if(!File.Exists(target))throw new InvalidOperationException("计算未产生结果："+error);
                var report=JObject.Parse(File.ReadAllText(target,Encoding.UTF8));lastReport=report;
                if((string)report["execution"]!="completed"){
                    status.Text=(string)report["error_type"]=="CandidateLimitReached"?"候选枚举达到计算上限，尚未生成完整候选集；这不表示模型无解，也不是报价未填写。":"候选计算未完成，原因见问题与计算报告。";
                    var detail=new StringBuilder();detail.AppendLine(status.Text);detail.AppendLine("详细原因："+report["error"]);
                    var context=report["context"];if(context!=null){detail.AppendLine("对应墙体："+context["group_id"]);detail.AppendLine("源模型构件："+context["source_ids"]);detail.AppendLine("节点模式组合："+context["node_modes"]);detail.AppendLine("枚举区间 mm："+context["interval_mm"]);detail.AppendLine("当前候选上限："+context["max_candidates_per_group"]);}
                    detail.AppendLine("未修改工程模型。");output.Text=detail.ToString();tabs.SelectedIndex=2;return;}
                var result=report["result"];var rows=new System.Collections.Generic.List<CandidateRow>();
                bool geometryCanApply=ConstraintModelApplication.CanApplyGeometryResult((JObject)result);
                if(geometryCanApply)ConstraintModelApplication.BuildPlan(captured,(JObject)result);
                foreach(JObject group in (JArray)result["groups"]??new JArray())
                    foreach(JObject c in (JArray)group["candidates"])rows.Add(new CandidateRow{Region=(string)c["group_id"],Id=((string)c["candidate_id"]).Substring(0,12),Panels=(int)c["panel_count"],Exceptions=(int)c["modulus_exception_count"],SeamMm=(double)c["seam_total_length"],Data=c});
                candidates.ItemsSource=rows;tabs.SelectedIndex=rows.Count>0?1:2;if(rows.Count>0)candidates.SelectedIndex=0;
                var text=new StringBuilder();text.AppendLine("已读取当前模型，当前展示 "+rows.Count+" 项完整区域划分。");
                int restoredSupports=(int?)captured["support_context_recovery"]?["restored_slab_count"]??0;
                if(restoredSupports>0)text.AppendLine("已恢复同一模型此前保存的 "+restoredSupports+" 块楼板支承数据，原校核状态保持不变；数据恢复不表示支承工程校核通过。");
                if(captured["support_context_cache_note"]!=null)text.AppendLine("支承上下文读写记录："+captured["support_context_cache_note"]+"。不阻止查看完整几何划分，相关工程信息保留为待补。");
                if((string)result["wall_exception_rule"]?["policy"]=="per_continuous_wall")
                    text.AppendLine("当前墙板模数规则：每面连续墙最多1块模数例外；同一连续墙的源片段、节点归属子段合并统计。不同连续墙分别计数。");
                var search=result["search"];if(search!=null){text.AppendLine("搜索状态："+Describe((string)search["status"]));text.AppendLine("全部有限域划分以路径图保存，不预设候选数量上限；仅重构求解器选中的完整划分。");foreach(var g in (JArray)search["groups"])text.AppendLine("区域 "+g["group_id"]+"：完整路径 "+g["complete_path_count"]+"，图节点 "+g["graph_nodes"]+"，合法板段 "+g["graph_edges"]);}
                foreach(var adaptation in (JArray)result["node_adaptations"]??new JArray())
                    text.AppendLine("节点 "+adaptation["node_id"]+"：已按确认口径使用既有T1实际贯通轮廓校核；C保持真实交集，未扩大。贯通墙 "+adaptation["through_wall_id"]+"；支臂墙 "+adaptation["branch_wall_id"]);
                foreach(JObject issue in (JArray)result["issues"]??new JArray()){
                    text.AppendLine("构件 "+issue["element_id"]+"："+Describe((string)issue["reason"]));
                    if(issue["floor_id"]!=null)text.AppendLine("  定位楼层："+issue["floor_name"]+"（"+issue["floor_id"]+"）；源构件："+issue["source_ids"]+"；模型坐标范围 [xmin,ymin,xmax,ymax] mm："+issue["world_bounds_mm"]);
                    if((string)issue["reason"]=="shared_wall_modulus_exception_budget"){
                        text.AppendLine("  共享范围 [楼层,连通墙组,方向]："+issue["scope"]+"；至少需要 "+issue["required_exception_count"]+" 块模数例外，允许 "+issue["allowed_exception_count"]+" 块。");
                        foreach(var affected in (JArray)issue["affected_regions"])text.AppendLine("  涉及墙体 "+affected["group_id"]+"，名义总长 "+affected["nominal_length_mm"]+" mm，至少需要模数例外 "+affected["minimum_exceptions"]+" 块。");
                    }
                    if(issue["other_id"]!=null)text.AppendLine("  关联构件："+issue["other_id"]);
                    if(issue["length_mm"]!=null)text.AppendLine("  名义总长 mm："+issue["length_mm"]+"；原始洞口 [左,下,右,上] mm："+issue["openings_mm"]);
                    foreach(var proof in (JArray)issue["continuous_opening_conflicts"]??new JArray())
                        text.AppendLine("  洞口的 400 mm 禁切区间为 "+proof["forbidden_cut_interval_mm"]+" mm。洞口所在板须延伸至墙体"+((string)proof["forced_end"]=="start"?"起点":"终点")+"，名义宽度至少为 "+proof["minimum_host_panel_width_mm"]+" mm，超过 "+proof["maximum_panel_width_mm"]+" mm 上限。");
                    if(issue["details"] is JValue)text.AppendLine("  诊断："+issue["details"]);
                }
                foreach(JObject group in (JArray)result["groups"]??new JArray())
                    foreach(JObject rejected in (JArray)group["generation_rejections"]??new JArray())
                        text.AppendLine("已淘汰几何模式，墙体 "+group["group_id"]+"，节点 "+rejected["node_id"]+"，模式 "+rejected["pattern_id"]+"："+Describe((string)rejected["reason"]));
                foreach(var item in (JArray)result["missing"]??new JArray())text.AppendLine("待填写项目参数："+item);
                text.AppendLine("候选尚未完成全部工程校核；全局成本和连接适配仍需继续接通。选中行仅控制预览；点击“应用几何划分到模型”会应用整栋组合，替换本次输入的墙板、楼板，保留原洞口；生成构件标记为待工程校核。请先保存工程。当前结果未写回模型。");output.Text=text.ToString();
                applyModel.IsEnabled=document!=null&&geometryCanApply;
                if(applyModel.IsEnabled)status.Text="完整几何划分已生成，可以点击“应用几何划分到模型”查看整栋划分结果。支承等工程信息另行校核，不阻止本次几何写回。";
                else if(rows.Count>0){status.Text=document==null?"完整几何结果已生成，但当前窗口未连接EasyBIM工程，无法写回。":"几何结果尚不完整或存在几何问题，不能应用整栋模型。具体原因见问题报告。";tabs.SelectedIndex=2;}
                else status.Text="尚未形成整栋完整划分："+Describe((string)result["status"])+"。具体构件与约束冲突见问题报告；未放宽约束、未修改模型。";
            }
            catch(Exception ex){status.Text=ex.Message;output.Text="候选计算未完成："+ex.Message;tabs.SelectedIndex=2;}
            finally{worker?.Dispose();worker=null;run.IsEnabled=source!=null;cancel.IsEnabled=false;}
        }
        private void ApplyToModel()
        {
            if(IsWorking||source==null||lastReport==null)return;
            applyModel.IsEnabled=false;
            try
            {
                var receipt=ConstraintModelApplication.Apply(document,source,(JObject)lastReport["result"],Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\constraint-model-applications")));
                lastReport["model_application"]=receipt;source=null;run.IsEnabled=false;
                status.Text="整栋划分结果已生成到模型，可返回模型查看。原门窗洞口保留，请保存工程。";
                string saved=PersistConditionsAfterApplication();if(saved!=null)status.Text+=" "+saved;
                output.AppendText(Environment.NewLine+status.Text+Environment.NewLine+"应用方案编号："+receipt["scheme_id"]);
                try{redraw?.Invoke();}catch(Exception ex){status.Text="模型已应用，但视图刷新失败，请手动刷新："+ex.Message;}
            }
            catch(Exception ex){status.Text="应用未完成："+ex.Message;if(ex.Data["rollback_verified"] is bool&&(bool)ex.Data["rollback_verified"])status.Text+=" 已回滚并核对原模型。";output.AppendText(Environment.NewLine+status.Text);tabs.SelectedIndex=2;}
        }
        private static string Describe(string reason)
        {
            switch(reason){
                case "geometry_feasible":return "已找到几何可行组合";
                case "shared_wall_modulus_exception_budget":return "同楼层、同连通墙组、同方向的墙体合计模数例外需求超过1块。";
                case "geometry_infeasible":return "当前有限分缝域内不存在满足已接通约束的完整组合";
                case "geometry_search_incomplete":return "搜索尚未完成，不能判断有解或无解";
                case "model_data_incomplete":return "存在模型信息缺失、节点分区待确认或局部约束冲突";
                case "source_geometry_incomplete":return "节点源几何尚不能按已确认规则完整分区";
                case "source_node_decomposition_unavailable":return "此交接的实际核心区之外仍存在连续墙带，无法直接拆成文本要求的独立支臂；需确认处理口径。";
                case "no_compact_geometry_path":return "全部既定节点模式与合法分缝路径均已检查，本区域未找到几何划分；详见洞口和节点诊断。";
                case "Pattern produces disconnected or nonrectangular panel":return "该节点模式分配后墙板不连通或外轮廓不为矩形，已淘汰此模式。";
                case "Half-depth source lacks independent HL/HR for this mode; no core expansion allowed":return "该半厚交接缺少此模式所需的独立HL/HR区域；未扩大C或补造分区。";
                case "Actual seam reconstruction produces empty/nonrectangular panel":return "扣除节点接缝后板体为空或不为矩形，已淘汰此模式。";
                case "nonrectangular_attributed_domain":return "节点归属后的墙体区域不为矩形。";
                case "no_wall_geometry_candidates":return "按当前节点模式、尺寸及洞口约束未生成墙体几何候选，请核对对应节点和构件。";
                case "nonpositive_wall_dimensions":return "源墙体长度、厚度或高度非正值。";
                case "model_span_direction_missing":return "模型未保存楼板跨向，未按长宽比推断。";
                case "existing_slab_support_relations_missing":return "未读取到前序模型的支承关系。";
                case "opening_host_ambiguous_or_missing":return "洞口宿主不明确，需要核对原模型关联。";
                case "overlapping_collinear_or_nonorthogonal_sources":return "源墙体存在不能直接合并的重叠或非正交交接。";
                default:return reason;
            }
        }
        private void DrawCandidate()
        {
            preview.Children.Clear();var row=candidates.SelectedItem as CandidateRow;if(row==null)return;
            var c=row.Data;bool wall=(string)c["element_category"]=="wall";var panels=(JArray)c["actual_geometry"]["panels"];var dims=(JArray)c["panel_dimensions"];
            var boxes=panels.Select(p=>
            {
                var pts=(JArray)p["coordinates"][0];
                return new[]{pts.Min(v=>(double)v[0]),pts.Min(v=>(double)v[1]),pts.Max(v=>(double)v[0]),pts.Max(v=>(double)v[1])};
            }).ToArray();
            if(boxes.Length==0)return;double min=boxes.Min(b=>b[0]),max=boxes.Max(b=>b[2]),low=wall?0:boxes.Min(b=>b[1]),top=wall?(double)dims[0]["height_mm"]:boxes.Max(b=>b[3]);
            double scale=Math.Min(Math.Max(1,preview.ActualWidth-40)/Math.Max(1,max-min),Math.Max(1,preview.ActualHeight-40)/Math.Max(1,top-low));
            for(int i=0;i<boxes.Length;i++)
            {
                var b=boxes[i];double bottom=wall?0:b[1],height=wall?(double)dims[i]["height_mm"]:b[3]-b[1];
                var rectangle=new Rectangle{Width=(b[2]-b[0])*scale,Height=height*scale,Fill=i%2==0?Brushes.LightSteelBlue:Brushes.LightBlue,Stroke=Brushes.SteelBlue,StrokeThickness=1};Canvas.SetLeft(rectangle,20+(b[0]-min)*scale);Canvas.SetTop(rectangle,20+(top-bottom-height)*scale);preview.Children.Add(rectangle);
                if(wall)foreach(JArray hole in (JArray)dims[i]["local_openings"]){var opening=new Rectangle{Width=((double)hole[2]-(double)hole[0])*scale,Height=((double)hole[3]-(double)hole[1])*scale,Fill=Brushes.White,Stroke=Brushes.Gray};Canvas.SetLeft(opening,20+(b[0]-min+(double)hole[0])*scale);Canvas.SetTop(opening,20+(top-(double)hole[3])*scale);preview.Children.Add(opening);}
            }
            previewLabel.Text=(wall?"当前连续墙立面候选":"当前楼板平面候选")+"，共 "+row.Panels+" 块构件。蓝色为扣缝后实体，白色为接缝、洞口或其他墙体所属的节点区域。";
        }
    }
}
