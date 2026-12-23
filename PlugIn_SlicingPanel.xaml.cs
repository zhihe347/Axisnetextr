using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Windows;
using EBAPI.Core;
using GuiDB;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public partial class PlugIn_SlicingPanel : Window
    {
        public static PlugIn_SlicingPanel _inst = null;
        private UserInterface ui;
        private Document doc;
        internal bool IsDocument(Document other)=>ReferenceEquals(doc,other);
        private bool _closeAfterWork;
        internal bool IsWorking=>_isGenerating || LoadingOverlay.Visibility==Visibility.Visible;
        private void CloseWhenIdle()
        {
            if(!_closeAfterWork || IsWorking || !IsLoaded)return;
            Dispatcher.BeginInvoke(new Action(()=>{
                if(_closeAfterWork && !IsWorking && IsLoaded)Close();
            }),System.Windows.Threading.DispatcherPriority.Background);
        }
        private Cmd_06_ModularSlicing.ModularSlicingPipeline _lastPipeline;
        private bool _isGenerating;
        private System.Threading.CancellationTokenSource _generationCancellation;
        private P5C3OnlineAgentAlgorithm _activeAgent;
        private string _generationStatus;
        private volatile bool _stopAfterCurrent;

        // Python API 地址
        private static readonly HttpClient httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private const string API_BASE = "http://127.0.0.1:8000";

        public PlugIn_SlicingPanel(ExternalCommandData commandData)
        {
            InitializeComponent();
            WorkflowUi.Apply(this);
            ui = commandData?.UI;
            doc = commandData?.Document;
            InitIntegerMode();
            cmbAlgorithmMode.SelectionChanged += (s,e)=>UpdateMode();
            cmbTransportMode.SelectionChanged += (s,e)=>UpdateMode();
            UpdateMode();
            InitEconomics();
            InitLayoutFeedback(commandData);
            WorkflowUi.Icon(btnViewHost,"cube");

            if (Application.Current != null) this.Owner = Application.Current.MainWindow;
            _inst = this;
            Closed+=(s,e)=>_generationCancellation?.Cancel();

        }

        public void OpenExperimentReplay1()
        {
            if (_isGenerating) { txtState.Text = "请等待当前划分完成后再打开实验复现1。"; return; }
            var replay=cmbAlgorithmMode.Items.OfType<System.Windows.Controls.ComboBoxItem>().FirstOrDefault(i=>(string)i.Content==ExperimentReplay1.Label);
            if(replay==null){replay=new System.Windows.Controls.ComboBoxItem{Content=ExperimentReplay1.Label};cmbAlgorithmMode.Items.Add(replay);}
            cmbAlgorithmMode.SelectedItem=replay;
            chkDirectExistingModel.IsChecked = true;
            btnGenerate_Click(this, new RoutedEventArgs());
        }

        private string _ruleWallGap="20", _ruleSlabGap="10";
        private bool _editingRuleGaps;

        private bool TryRuleGaps(out double wall,out double slab)
        {
            var style=System.Globalization.NumberStyles.Float;
            var culture=System.Globalization.CultureInfo.CurrentCulture;
            bool validWall=double.TryParse(txtVerticalGap.Text,style,culture,out wall);
            bool validSlab=double.TryParse(txtSlabGap.Text,style,culture,out slab);
            return validWall && validSlab && wall>0 && slab>0 && StructuralLayoutWorkflow.Finite(wall+slab);
        }

        private void UpdateMode()
        {
            if(_editingRuleGaps)
            {
                _ruleWallGap=txtVerticalGap.Text;
                _ruleSlabGap=txtSlabGap.Text;
            }
            _editingRuleGaps=cmbAlgorithmMode.SelectedIndex==0;
            SetIntegerColumnLabels(IsIntegerMode);
            _integerOptions.Visibility=IsIntegerMode?Visibility.Visible:Visibility.Collapsed;
            foreach(var control in _legacySlicingOptions)
                control.Key.Visibility=IsIntegerMode?Visibility.Collapsed:control.Value;
            if(IsIntegerMode)
            {
                cmbTransportMode.IsEnabled=false;chkEconomic.IsEnabled=false;txtCandidateCount.IsEnabled=false;
                txtVerticalGap.IsEnabled=false;txtSlabGap.IsEnabled=false;
                txtModeHint.Text="整数规划（墙板与楼板联合划分）";
                txtRuleSummary.Text="主问题选分缝与节点模式，子问题按尺寸、区间和投影校核连接空间，并估算项目费用。";
                return;
            }
            if (IsExperimentReplay)
            {
                txtVerticalGap.Text = "10"; txtSlabGap.Text = "10";
                txtVerticalGap.IsEnabled = false; txtSlabGap.IsEnabled = false;
                cmbTransportMode.SelectedIndex = 1; cmbTransportMode.IsEnabled = false;
                chkEconomic.IsChecked = false; chkEconomic.IsEnabled = false;
                txtCandidateCount.IsEnabled = false;
                txtModeHint.Text = "实验复现 1（固定尺寸，单一方案）";
                txtRuleSummary.Text = "A—B两侧墙：1490、1490、1490；1—2上下墙：3590、3590。\n上下两侧楼板：2390、2190、2390。均为净板宽，内部拼缝10 mm，墙板交接与拐角拼缝5 mm；边界不符时停止。";
                return;
            }
            txtVerticalGap.IsEnabled=txtSlabGap.IsEnabled=_editingRuleGaps;
            txtVerticalGap.Text=_editingRuleGaps?_ruleWallGap:"20";
            txtSlabGap.Text=_editingRuleGaps?_ruleSlabGap:"10";
            cmbTransportMode.IsEnabled=cmbAlgorithmMode.SelectedIndex!=2;
            if(!cmbTransportMode.IsEnabled || (cmbAlgorithmMode.SelectedIndex!=3&&cmbAlgorithmMode.SelectedIndex!=4&&cmbTransportMode.SelectedIndex==2))cmbTransportMode.SelectedIndex=0;
            bool automatic=cmbTransportMode.SelectedIndex==2;
            bool milp=cmbAlgorithmMode.SelectedIndex==4;
            if(automatic||milp)chkEconomic.IsChecked=true;
            chkEconomic.IsEnabled=!automatic&&!milp;
            txtCandidateCount.IsEnabled=!milp&&chkEconomic.IsChecked==true;
            txtModeHint.Text="";
            txtRuleSummary.Text="墙板运输限宽 "+(cmbTransportMode.SelectedIndex==2?"2700 / 4200（分别计算）":cmbTransportMode.SelectedIndex==1?"4200":"2700")+" mm。T/L 节点断开、洞口禁切区与最终可行性检查保留。\n"+
                (milp?"MILP：整墙统一对应一侧，接缝中心线严格重合。优化基本作业、类型、拼缝及运输吊装估算；钢板螺栓连接另行复算。":cmbAlgorithmMode.SelectedIndex==3?"整栋协同：楼板硬下限 900 mm、优选 1200 mm、上限 2500 mm；跨层对缝及协调豁免逐项报告。":"当前模式的板宽、洞口及跨层校验结果以实际划分报告为准。");
        }
        private void ExportPhaseTwoSource_Click(object sender,RoutedEventArgs e)
        {
            if(_isGenerating){txtState.Text="请等待当前计算结束后再导出。";return;}
            if(doc==null){txtState.Text="未连接工程，无法读取源模型。";return;}
            try
            {
                var snapshot=PhaseTwoSourceCapture.Capture(doc,chkDirectExistingModel.IsChecked==true,_costProfile);
                var dialog=new SaveFileDialog{Filter="新算法源模型快照 (*.json)|*.json",FileName="新算法源模型快照.json"};
                if(dialog.ShowDialog(this)!=true)return;
                File.WriteAllText(dialog.FileName,snapshot.ToString(),new UTF8Encoding(false));
                txtState.Text="已导出源模型核对数据，工程未修改。此文件用于新算法接入验证，尚未完成连接与工程校核。";
            }
            catch(Exception ex){txtState.Text="源模型快照导出失败："+ex.Message;}
        }

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
            if(_isGenerating)return;
            if(doc==null||ui==null){txtState.Text="未连接模型。";return;}
            if(IsIntegerMode){RunIntegerWorkflow();return;}
            bool directExistingModel = chkDirectExistingModel.IsChecked == true;
            string inputToken;
            HashSet<string> layoutIds;
            string layoutReason;
            if (!StructuralLayoutHost.TryGetSlicingInput(doc, directExistingModel, out layoutIds, out inputToken, out layoutReason))
            {
                txtState.Text=layoutReason;
                return;
            }

            bool replay1 = IsExperimentReplay;
            bool isSpecialTransport = cmbTransportMode.SelectedIndex == 1;
            string transportLabel = isSpecialTransport ? "特种超宽运输" : "常规标准运输";
            bool useP4B = cmbAlgorithmMode.SelectedIndex == 1;
            bool useP5C2 = cmbAlgorithmMode.SelectedIndex == 2;
            bool useMilp = cmbAlgorithmMode.SelectedIndex == 4;
            if(useMilp){
                var missing=_costProfile.ValidateMilpInputs(cmbTransportMode.SelectedIndex!=1,cmbTransportMode.SelectedIndex!=0);
                if(missing.Count>0){
                    txtState.Text="项目成本与施工条件缺少 "+string.Join("、",missing)+"。";
                    return;
                }
            }
            bool useP5C3 = cmbAlgorithmMode.SelectedIndex == 3;
            string algorithmLabel = useMilp ? P5C3OnlineAgentAlgorithm.MilpModeLabel : useP5C3
                ? P5C3OnlineAgentAlgorithm.ModeLabel
                : useP5C2
                ? P5C2PrescribedAlgorithm.ModeLabel
                : useP4B
                ? "P4-B实验模式（seed 101，确定性，无规则回退）"
                : "生产模式（旧PPO/规则自动择优）";
            double vertGap=replay1?10.0:20.0,slabGap=10.0;
            if(cmbAlgorithmMode.SelectedIndex==0 && !TryRuleGaps(out vertGap,out slabGap))
            {
                txtState.Text="墙板竖缝和楼板拼缝均须大于 0 mm。";
                return;
            }
            if(useP5C2) isSpecialTransport=false;

            double lapWidth,lapDepth,parapetHeight;
            if(!double.TryParse(txtLapWidth.Text,out lapWidth)||!double.TryParse(txtLapDepth.Text,out lapDepth)||!double.TryParse(txtParapetHeight.Text,out parapetHeight)||
               lapWidth<=0||lapDepth<=0||parapetHeight<=0||double.IsNaN(lapWidth+lapDepth+parapetHeight)||double.IsInfinity(lapWidth+lapDepth+parapetHeight))
            {txtState.Text="构造尺寸必须是有限的正数。";return;}

            // 钢板钢号：基础单价 + 加工费1500/T + 运费100/T (Excel row 2.3)
            const double processingSurcharge = 1.5;  // 1500元/T 加工费
            const double freightSurcharge = 0.1;     // 100元/T 运费
            string steelGrade = "Q235B";
            double steelPricePerKg = 3.5 + processingSurcharge + freightSurcharge;
            switch (cmbSteelGrade.SelectedIndex)
            {
                case 0: steelGrade = "Q235B"; steelPricePerKg = 3.5 + processingSurcharge + freightSurcharge; break;
                case 1: steelGrade = "Q355B"; steelPricePerKg = 3.7 + processingSurcharge + freightSurcharge; break;
                case 2: steelGrade = "Q390";  steelPricePerKg = 3.9 + processingSurcharge + freightSurcharge; break;
                case 3: steelGrade = "Q420";  steelPricePerKg = 4.1 + processingSurcharge + freightSurcharge; break;
            }
            double.TryParse(txtDistance.Text, out double distanceKm);
            if (distanceKm <= 0) distanceKm = 100.0;

            // 区域选择
            string region = "datong";
            if (cmbRegion.SelectedItem is System.Windows.Controls.ComboBoxItem item && item.Tag != null)
                region = item.Tag.ToString();

            bool autoTransport=cmbTransportMode.SelectedIndex==2;
            bool economic=chkEconomic.IsChecked==true||autoTransport;
            var constructionSettings=_floorConstruction.Select(f=>f.Copy()).ToList();
            if(economic&&!useP5C3&&!useMilp){txtState.Text="经济优选目前接入“整栋协同优化划分”，请选择该模式；其他模式可关闭经济优选后使用。";return;}
            int attempts=1;
            if(economic&&!useMilp&&(!int.TryParse(txtCandidateCount.Text,out attempts)||attempts<2||attempts>8)){txtState.Text="候选尝试次数请填 2～8。";return;}
            try{_costProfile.Nodes.Validate();}catch(Exception ex){txtState.Text=ex.Message;return;}
            if(autoTransport)attempts*=2; // Equal attempts per mode, interleaved so both modes get a baseline first.
            _autoTransportForRun=autoTransport;_transportRunComplete=false;
            string batchInputToken=inputToken;
            btnClear.Visibility=Visibility.Collapsed;
            _reviewOnly=false;_importedComparison=null;_economicModeForRun=economic;_applied=false;_applicationRecord=null;_pendingSchemes.Clear();_lastPipeline=null;
            gridCostSchemes.ItemsSource=null;btnApplyScheme.IsEnabled=false;btnExport.IsEnabled=false;
            _generationCancellation=new System.Threading.CancellationTokenSource();
            _stopAfterCurrent=false;_isGenerating=true;btnStopCandidates.IsEnabled=true;panelSlicingInputs.IsEnabled=false;tabConstruction.IsEnabled=false;btnClear.IsEnabled=false;
            LoadingOverlay.Visibility=Visibility.Visible;btnGenerate.IsEnabled=false;txtState.Text="正在生成并校验候选…";
            _generationStatus=txtState.Text;
            var runClock=System.Diagnostics.Stopwatch.StartNew();
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            timer.Tick+=(s,args)=>{txtState.Text=(_stopAfterCurrent?"停止后续请求，等待当前完成；":"")+_generationStatus+"，已用 "+runClock.Elapsed.ToString(@"mm\:ss");txtLoadingProgress.Text=(_stopAfterCurrent?"正在停止":"服务运行中")+"，已用 "+(int)runClock.Elapsed.TotalSeconds+" 秒";};timer.Start();
            ui.RunInChildThread(async (obj)=>
            {
                var candidates=new List<SlicingCandidatePreview>();var log=new StringBuilder();
                int attemptsFinished=0;
                var batches=new[]{new Cmd_06_ModularSlicing.SlicingBatchPreparation(),new Cmd_06_ModularSlicing.SlicingBatchPreparation()};
                try
                {
                    foreach(var prepared in batches)prepared.RequireToken(batchInputToken);
                    for(int attempt=0;attempt<attempts;attempt++)
                    {
                        if(_stopAfterCurrent){log.AppendLine("用户已停止后续候选；本次已完成的结果保留。");break;}
                        // Every candidate in this comparison must refer to the same source model.
                        // Pipeline verifies the current token before accessing shared preparation.
                        int current=attempt;
                        bool special=autoTransport?attempt%2==1:isSpecialTransport;
                        int modeAttempt=autoTransport?attempt/2:attempt;
                        string modeName=special?"超宽运输":"常规运输";
                        var batch=batches[special?1:0];
                        var timing=new SlicingPerformance{Progress=stage=>Dispatcher.Invoke(()=>{_generationStatus=modeName+"候选 "+(current+1)+" / "+attempts+"："+stage;txtState.Text=_generationStatus;})};
                        var validations=new SlicingValidationQueue();
                        SlicingCandidatePreview completedRow=null;
                        try
                        {
                            Cmd_06_ModularSlicing.ISlicingAlgorithm algorithm;
                            if(replay1)algorithm=new ExperimentReplay1();
                            else if(useMilp){_activeAgent=new P5C3OnlineAgentAlgorithm{IsMilp=true,MilpProfile=Newtonsoft.Json.JsonConvert.DeserializeObject<SlicingCostProfile>(Newtonsoft.Json.JsonConvert.SerializeObject(_costProfile),new Newtonsoft.Json.JsonSerializerSettings{ObjectCreationHandling=Newtonsoft.Json.ObjectCreationHandling.Replace}),Cancellation=_generationCancellation.Token};algorithm=_activeAgent;}
                            else if(useP5C3){_activeAgent=new P5C3OnlineAgentAlgorithm(modeAttempt==0?(int?)null:100+modeAttempt){Cancellation=_generationCancellation.Token};algorithm=_activeAgent;}
                            else if(useP5C2)algorithm=new P5C2PrescribedAlgorithm();
                            else if(useP4B)algorithm=new Cmd_06_ModularSlicing.DrlSlicingAlgorithm(Cmd_06_ModularSlicing.SlicingConfig.P5AApiEndpoint,"p4b_agent_no_fallback",Cmd_06_ModularSlicing.SlicingConfig.P5AModelSha256,true,algorithmLabel);
                            else algorithm=new Cmd_06_ModularSlicing.DrlSlicingAlgorithm();
                            var pipeline=new Cmd_06_ModularSlicing.ModularSlicingPipeline(doc,ui,algorithm,new Cmd_06_ModularSlicing.DefaultScoringStrategy());
                            pipeline.Cancellation=_generationCancellation.Token;pipeline.BatchPreparation=batch;pipeline.Performance=timing;pipeline.ValidationQueue=validations;
                            pipeline.PreferWholePanels=useP5C3&&economic&&modeAttempt%2==1;
                            pipeline.ConstructionLapWidthMm=lapWidth;pipeline.ConstructionLapDepthMm=lapDepth;pipeline.ConstructionParapetHeightMm=parapetHeight;
                            pipeline.FloorConstruction=constructionSettings.Select(f=>f.Copy()).ToList();
                            var result=await pipeline.ExecuteRankedSchemesAsync(special,vertGap,slabGap,steelGrade,steelPricePerKg,distanceKm,region,directExistingModel);
                            StructuralLayoutHost.RequireSlicingInputUnchanged(doc,directExistingModel,batchInputToken);
                            if(result.ApplyModifications==null)throw new InvalidOperationException(result.Report);
                            _generationCancellation.Token.ThrowIfCancellationRequested();
                            var data=pipeline.LastSchemeData;
                            if(candidates.Any(c=>c.TransportMode==modeName&&c.SchemeId==data.SchemeId)){log.AppendLine("候选 "+(attempt+1)+" 与已有划分相同，已去重。");continue;}
                            var row=new SlicingCandidatePreview{Name=SchemeName(candidates.Count),TransportMode=modeName,SchemeId=data.SchemeId,Walls=data.WallCount,Slabs=data.SlabCount,Pipeline=pipeline,Apply=result.ApplyModifications,Report=result.Report};
                            if(replay1) row.Name=ExperimentReplay1.Label;
                            row.Geometry=CaptureCandidateGeometry(data);
                            if(candidates.Any(c=>c.TransportMode==modeName&&GeometrySignature(c.Geometry)==GeometrySignature(row.Geometry))){log.AppendLine("第 "+(attempt+1)+" 次尝试的构件几何与已有方案相同，未重复展示。");continue;}
                            row.MilpReceipt=useMilp?_activeAgent.MilpReceipt:null;
                            row.ReviewSummary=useMilp?_activeAgent.MilpSummary:"上下层配对墙："+data.FinalVerticalPairCount+" 对，最大缝偏差 "+data.FinalMaximumVerticalSeamOffsetMm.ToString("0.###")+" mm；墙板投影协调 "+data.CoordinatedWallSlabProjectionCount+" / "+data.WallSlabProjectionCount+"；边界豁免 "+data.EdgeExemptProjectionCount+"；板宽冲突豁免 "+data.ConflictExemptProjectionCount+"；低于优选板宽 "+data.BelowPreferredSlabPanelCount+" 块。结构承载力未在此验算。";
                            row.OpeningCrossingSeamCount=data.OpeningCrossingSeamCount;
                            if(economic)
                            {
                                timing.Begin("预计算节点与工程量");
                                try{row.Quantities=SlicingQuantityCollector.Collect(doc,data,_costProfile,vertGap,slabGap,timing.Begin);}
                                catch(Exception ex){row.QuantityError="工程量预计算未完成："+ex.Message;row.NodePreviewInput=SlicingQuantityCollector.CaptureDiagnostic(data);}
                            }
                            _generationCancellation.Token.ThrowIfCancellationRequested();
                            candidates.Add(row);
                            completedRow=row;
                        }
                        catch(OperationCanceledException){log.AppendLine("本批已停止，未完成方案未加入比较。");break;}
                        catch(SlicingServiceUnavailableException ex)
                        {
                            log.AppendLine("候选 "+(attempt+1)+" 服务异常："+ex.Message);
                            log.AppendLine("已停止后续候选，避免对异常或仍在运行的服务重复发送请求。");
                            break;
                        }
                        catch(Exception ex){log.AppendLine("候选 "+(attempt+1)+" 未通过："+ex.Message);}
                        finally
                        {
                            attemptsFinished++;
                            try{await validations.CompleteAsync(_generationCancellation.Token);}catch(Exception ex){log.AppendLine(ex.Message);if(completedRow!=null)candidates.Remove(completedRow);completedRow=null;}
                            if(completedRow!=null)
                            {
                                Dispatcher.Invoke(()=>{
                                    StructuralLayoutHost.RequireSlicingInputUnchanged(doc,directExistingModel,batchInputToken);
                                    timing.Begin("运输、起重与经济评价");
                                    _pendingSchemes.Add(completedRow);_candidateLog=log.ToString();RefreshCostComparison();tabEconomics.IsSelected=true;
                                    timing.End();
                                    LoadingOverlay.Visibility=Visibility.Collapsed;
                                });
                            }
                            string elapsed=timing.ToString();log.AppendLine("候选 "+(attempt+1)+"\n"+elapsed);
                            if(completedRow!=null)Dispatcher.Invoke(()=>{completedRow.Report+="\n"+elapsed;_candidateLog=log.ToString();ShowSelectedCost();});
                        }
                    }
                    Dispatcher.Invoke(()=>
                    {
                        StructuralLayoutHost.RequireSlicingInputUnchanged(doc,directExistingModel,batchInputToken);
                        _candidateLog=log.ToString();RefreshCostComparison();tabEconomics.IsSelected=true;
                        txtState.Text=(_stopAfterCurrent?"已停止，已完成结果保留。":"")+(candidates.Count>0?"已生成 "+candidates.Count+" 个不同方案，尚未写入模型。":"没有生成可用候选，请查看结果。");
                        txtDetails.Text=_candidateLog;
                    });
                }
                catch(Exception ex){log.AppendLine("候选生成失败："+ex.Message);Dispatcher.Invoke(()=>{_pendingSchemes.Clear();gridCostSchemes.ItemsSource=null;txtState.Text="候选生成失败："+ex.Message;});}
                finally{Dispatcher.Invoke(()=>{timer.Stop();_isGenerating=false;_activeAgent=null;btnStopCandidates.IsEnabled=false;panelSlicingInputs.IsEnabled=true;tabConstruction.IsEnabled=true;btnClear.IsEnabled=true;btnClose.IsEnabled=true;
                    LoadingOverlay.Visibility=Visibility.Collapsed;btnGenerate.IsEnabled=true;CloseWhenIdle();
                    _transportRunComplete=!_stopAfterCurrent&&attemptsFinished==attempts;
                    RefreshCostComparison();
                    if(autoTransport&&_transportRunComplete){var recommended=_pendingSchemes.Where(c=>c.Rank>0).OrderBy(c=>c.Rank).FirstOrDefault();if(recommended!=null)gridCostSchemes.SelectedItem=recommended;}
                    try{var folder=Path.Combine(Path.GetTempPath(),"EasyBIM","slicing-performance");Directory.CreateDirectory(folder);
                        var path=Path.Combine(folder,DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt");File.WriteAllText(path,log.ToString()+"\n整批耗时："+runClock.Elapsed.TotalSeconds.ToString("0.00")+" 秒",Encoding.UTF8);
                        txtDetails.Text=log+"\n耗时记录："+path;}catch(Exception ex){txtDetails.Text=log+"\n耗时记录未保存："+ex.Message;}
                });}
            },null,false);
        }
       private async void btnWholeBuildingAgent_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择已核验的整栋协同优化划分方案文件",
                Filter = "整栋协同优化划分文件 (*.json)|*.json",
                Multiselect = false
            };
            if (dialog.ShowDialog() != true) return;
            btnWholeBuildingAgent.IsEnabled = false;
            LoadingOverlay.Visibility = Visibility.Visible;
            try
            {
                var problem = JObject.Parse(File.ReadAllText(dialog.FileName, Encoding.UTF8));
                var result = await new P5C3AgentClient().PredictBuildingAsync(problem);
                var lines = new StringBuilder();
                lines.AppendLine("整栋协同优化划分方案预览");
                lines.AppendLine("Frozen model: seed757 / step75021");
                lines.AppendLine("Selected entities: " + result.CandidateByEntityUid.Count);
                lines.AppendLine("Ten-tier objective: [" + string.Join(", ", result.Objective) + "]");
                lines.AppendLine("Correlation ID: " + result.CorrelationId);
                lines.AppendLine();
                lines.AppendLine("Read-only preview passed model hash, graph hash, entity order, candidate coverage and hard-feasibility checks.");
                lines.AppendLine("The live EasyBIM model is not modified until candidate-to-element write-back mapping is separately audited.");
                txtDetails.Text = lines.ToString();
            }
            catch (Exception ex)
            {
                txtState.Text="离线方案未加载。"+ex.Message;
            }
            finally
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                btnWholeBuildingAgent.IsEnabled = true;CloseWhenIdle();
            }
        }
        private void btnExport_Click(object sender, RoutedEventArgs e) { ExportCostComparison(); }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            ClearAppliedComponents();
        }

        private void ViewHost_Click(object sender,RoutedEventArgs e) => WorkflowWindows.ViewModel(this);

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        protected override void OnClosed(EventArgs e) { if(ReferenceEquals(this,_inst))_inst = null; base.OnClosed(e); }
    }
}
