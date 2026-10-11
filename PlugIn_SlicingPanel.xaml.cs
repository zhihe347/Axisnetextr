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
        private Cmd_06_ModularSlicing.ModularSlicingPipeline _lastPipeline;
        private bool _isGenerating;
        private string _generationStatus;

        // Python API 地址
        private static readonly HttpClient httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private const string API_BASE = "http://127.0.0.1:8000";

        public PlugIn_SlicingPanel(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData?.UI;
            doc = commandData?.Document;
            cmbAlgorithmMode.SelectionChanged += (s,e)=>UpdateMode();
            cmbTransportMode.SelectionChanged += (s,e)=>UpdateMode();
            UpdateMode();
            InitEconomics();

            if (Application.Current != null) this.Owner = Application.Current.MainWindow;
            _inst = this;

            this.Loaded += (s, e) =>
            {
                if (this.Owner != null)
                {
                    this.Left = this.Owner.Left + 200;
                    this.Top = this.Owner.Top + (this.Owner.Height - this.Height) / 2;
                }
            };
        }

        private void UpdateMode()
        {
            txtVerticalGap.IsEnabled=false;txtSlabGap.IsEnabled=false;
            txtVerticalGap.Text="20";txtSlabGap.Text="10";
            cmbTransportMode.IsEnabled=cmbAlgorithmMode.SelectedIndex!=2;
            if(!cmbTransportMode.IsEnabled)cmbTransportMode.SelectedIndex=0;
            txtModeHint.Text="";
            txtRuleSummary.Text="墙板运输限宽 "+(cmbTransportMode.SelectedIndex==1?"4200":"2700")+" mm。T/L 节点断开、洞口禁切区与最终可行性检查保留。\n"+
                (cmbAlgorithmMode.SelectedIndex==3?"整栋协同：楼板硬下限 900 mm、优选 1200 mm、上限 2500 mm；跨层对缝及协调豁免逐项报告。":"当前模式的板宽、洞口及跨层校验结果以实际划分报告为准。");
        }
        private void btnCheck_Click(object sender,RoutedEventArgs e)
        {
            if(doc==null){txtState.Text="离线界面预览，未连接模型。";return;}
            HashSet<string> ids;string token,reason;
            bool ready=StructuralLayoutHost.TryGetSlicingInput(doc,chkDirectExistingModel.IsChecked==true,out ids,out token,out reason);
            txtState.Text=ready?"模型输入检查通过 · "+ids.Count+" 个对象，构造与节点将在划分时校验。":reason;
        }

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
            if(_isGenerating)return;
            if(doc==null||ui==null){txtState.Text="未连接模型。";return;}
            bool directExistingModel = chkDirectExistingModel.IsChecked == true;
            string inputToken;
            HashSet<string> layoutIds;
            string layoutReason;
            if (!StructuralLayoutHost.TryGetSlicingInput(doc, directExistingModel, out layoutIds, out inputToken, out layoutReason))
            {
                MessageBox.Show(layoutReason, "划分输入检查", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            bool isSpecialTransport = cmbTransportMode.SelectedIndex == 1;
            string transportLabel = isSpecialTransport ? "特种超宽运输" : "常规标准运输";
            bool useP4B = cmbAlgorithmMode.SelectedIndex == 1;
            bool useP5C2 = cmbAlgorithmMode.SelectedIndex == 2;
            bool useP5C3 = cmbAlgorithmMode.SelectedIndex == 3;
            string algorithmLabel = useP5C3
                ? P5C3OnlineAgentAlgorithm.ModeLabel
                : useP5C2
                ? P5C2PrescribedAlgorithm.ModeLabel
                : useP4B
                ? "P4-B实验模式（seed 101，确定性，无规则回退）"
                : "生产模式（旧PPO/规则自动择优）";
            double vertGap=20.0,slabGap=10.0;
            if (useP5C2)
            {
                isSpecialTransport = false;
                vertGap = 20.0;
                slabGap = 10.0;
            }
            else if (useP5C3)
            {
                // Latest P5-C3 supports both 2700 mm standard and 4200 mm special transport.
                vertGap = 20.0;
                slabGap = 10.0;
            }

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

            bool economic=chkEconomic.IsChecked==true;
            var constructionSettings=_floorConstruction.Select(f=>f.Copy()).ToList();
            if(economic&&!useP5C3){txtState.Text="经济优选目前接入整栋协同划分模式，请选择 P5-C3；其他模式可关闭经济优选后使用。";return;}
            int attempts;
            if(!int.TryParse(txtCandidateCount.Text,out attempts)||attempts<2||attempts>8){txtState.Text="候选尝试次数请填 2～8。";return;}
            if(!economic)attempts=1;
            try{_costProfile.Nodes.Validate();}catch(Exception ex){txtState.Text=ex.Message;return;}
            string batchInputToken=inputToken;
            _economicModeForRun=economic;_applied=false;_applicationRecord=null;_pendingSchemes.Clear();_lastPipeline=null;
            gridCostSchemes.ItemsSource=null;btnApplyScheme.IsEnabled=false;btnExport.IsEnabled=false;
            _isGenerating=true;panelSlicingInputs.IsEnabled=false;tabConstruction.IsEnabled=false;btnClear.IsEnabled=false;btnClose.IsEnabled=false;
            LoadingOverlay.Visibility=Visibility.Visible;btnGenerate.IsEnabled=false;txtState.Text="正在生成并校验候选…";
            _generationStatus=txtState.Text;
            var runClock=System.Diagnostics.Stopwatch.StartNew();
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            timer.Tick+=(s,args)=>{txtState.Text=_generationStatus+" · 已用 "+runClock.Elapsed.ToString(@"mm\:ss");txtLoadingProgress.Text=txtState.Text;};timer.Start();
            ui.RunInChildThread(async (obj)=>
            {
                var candidates=new List<SlicingCandidatePreview>();var log=new StringBuilder();
                var batch=new Cmd_06_ModularSlicing.SlicingBatchPreparation();
                try
                {
                    batch.RequireToken(batchInputToken);
                    for(int attempt=0;attempt<attempts;attempt++)
                    {
                        // Every candidate in this comparison must refer to the same source model.
                        // Pipeline verifies the current token before accessing shared preparation.
                        int current=attempt;
                        var timing=new SlicingPerformance{Progress=stage=>Dispatcher.Invoke(()=>{_generationStatus="候选 "+(current+1)+" / "+attempts+"："+stage;txtState.Text=_generationStatus;txtLoadingProgress.Text=_generationStatus;})};
                        var validations=new SlicingValidationQueue();
                        SlicingCandidatePreview completedRow=null;
                        try
                        {
                            Cmd_06_ModularSlicing.ISlicingAlgorithm algorithm;
                            if(useP5C3)algorithm=new P5C3OnlineAgentAlgorithm(attempt==0?(int?)null:100+attempt);
                            else if(useP5C2)algorithm=new P5C2PrescribedAlgorithm();
                            else if(useP4B)algorithm=new Cmd_06_ModularSlicing.DrlSlicingAlgorithm(Cmd_06_ModularSlicing.SlicingConfig.P5AApiEndpoint,"p4b_agent_no_fallback",Cmd_06_ModularSlicing.SlicingConfig.P5AModelSha256,true,algorithmLabel);
                            else algorithm=new Cmd_06_ModularSlicing.DrlSlicingAlgorithm();
                            var pipeline=new Cmd_06_ModularSlicing.ModularSlicingPipeline(doc,ui,algorithm,new Cmd_06_ModularSlicing.DefaultScoringStrategy());
                            pipeline.BatchPreparation=batch;pipeline.Performance=timing;pipeline.ValidationQueue=validations;
                            pipeline.PreferWholePanels=useP5C3&&economic&&attempt%2==1;
                            pipeline.ConstructionLapWidthMm=lapWidth;pipeline.ConstructionLapDepthMm=lapDepth;pipeline.ConstructionParapetHeightMm=parapetHeight;
                            pipeline.FloorConstruction=constructionSettings.Select(f=>f.Copy()).ToList();
                            var result=await pipeline.ExecuteRankedSchemesAsync(isSpecialTransport,vertGap,slabGap,steelGrade,steelPricePerKg,distanceKm,region,directExistingModel);
                            StructuralLayoutHost.RequireSlicingInputUnchanged(doc,directExistingModel,batchInputToken);
                            if(result.ApplyModifications==null)throw new InvalidOperationException(result.Report);
                            var data=pipeline.LastSchemeData;
                            if(candidates.Any(c=>c.SchemeId==data.SchemeId)){log.AppendLine("候选 "+(attempt+1)+" 与已有划分相同，已去重。");continue;}
                            var row=new SlicingCandidatePreview{Name=attempt==0?"原 Agent 基准方案":"Agent 候选 "+(attempt+1),SchemeId=data.SchemeId,Walls=data.WallCount,Slabs=data.SlabCount,Pipeline=pipeline,Apply=result.ApplyModifications,Report=result.Report};
                            if(pipeline.PreferWholePanels)row.Name="整板优先候选 "+(attempt+1);
                            row.OpeningCrossingSeamCount=data.OpeningCrossingSeamCount;
                            if(economic)
                            {
                                timing.Begin("预计算节点与工程量");
                                try{row.Quantities=SlicingQuantityCollector.Collect(doc,data,_costProfile,vertGap,slabGap,timing.Begin);}
                                catch(Exception ex){row.QuantityError="工程量预计算未完成："+ex.Message;row.NodePreviewInput=SlicingQuantityCollector.CaptureDiagnostic(data);}
                            }
                            candidates.Add(row);
                            completedRow=row;
                        }
                        catch(SlicingServiceUnavailableException ex)
                        {
                            log.AppendLine("候选 "+(attempt+1)+" 服务异常："+ex.Message);
                            log.AppendLine("已停止后续候选，避免对异常或仍在运行的服务重复发送请求。");
                            break;
                        }
                        catch(Exception ex){log.AppendLine("候选 "+(attempt+1)+" 未通过："+ex.Message);}
                        finally
                        {
                            try{await validations.CompleteAsync();}catch(Exception ex){log.AppendLine(ex.Message);if(completedRow!=null)candidates.Remove(completedRow);completedRow=null;}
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
                        txtState.Text=candidates.Count>0?"已生成 "+candidates.Count+" 个不同方案，尚未写入模型。":"没有生成可用候选，请查看结果。";
                        txtDetails.Text=_candidateLog;
                    });
                }
                catch(Exception ex){log.AppendLine("候选生成失败："+ex.Message);Dispatcher.Invoke(()=>{_pendingSchemes.Clear();gridCostSchemes.ItemsSource=null;txtState.Text="候选生成失败："+ex.Message;});}
                finally{Dispatcher.Invoke(()=>{timer.Stop();_isGenerating=false;panelSlicingInputs.IsEnabled=true;tabConstruction.IsEnabled=true;btnClear.IsEnabled=true;btnClose.IsEnabled=true;
                    LoadingOverlay.Visibility=Visibility.Collapsed;btnGenerate.IsEnabled=true;ShowSelectedCost();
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
                Title = "Select an audited P5-C3 whole-building problem",
                Filter = "P5-C3 building problem (*.json)|*.json",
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
                lines.AppendLine("P5-C3 whole-building coordinated scheme preview");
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
                MessageBox.Show("Whole-building inference failed: " + ex.Message, "P5-C3", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                btnWholeBuildingAgent.IsEnabled = true;
            }
        }
        private void btnExport_Click(object sender, RoutedEventArgs e) { ExportCostComparison(); }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            if(_isGenerating)return;
            if(doc==null||ui==null)return;
            InvalidateCandidates();
            ui.RunInMainThread(() =>
            {
                using (new Transaction("清理拆分模型"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> toRemove = new List<DbElement>();
                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                    {
                        if (ele is EbWallPanel || ele is EbSlab || ele is EbWallHole || ele.GetType().Name.Contains("Axis")) toRemove.Add(ele);
                    }
                    foreach (var ele in toRemove) doc.RemoveElement(ele);
                    txtDetails.Text = "清理完成。请重新生成宏观骨架后进行拆分。";
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
        }

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        protected override void OnClosed(EventArgs e) { _inst = null; base.OnClosed(e); }
    }
}
