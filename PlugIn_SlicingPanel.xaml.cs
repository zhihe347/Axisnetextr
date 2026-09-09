using System;
using System.Collections.Generic;
using System.IO;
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

        // Python API 地址
        private static readonly HttpClient httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private const string API_BASE = "http://127.0.0.1:8000";

        public PlugIn_SlicingPanel(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;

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

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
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
            double.TryParse(txtVerticalGap.Text, out double vertGap);
            double.TryParse(txtSlabGap.Text, out double slabGap);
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

            LoadingOverlay.Visibility = Visibility.Visible;
            btnGenerate.IsEnabled = false;

            ui.RunInChildThread(async (obj) =>
            {
                try
                {
                    Cmd_06_ModularSlicing.ISlicingAlgorithm algorithm;
                    if (useP5C3)
                        algorithm = new P5C3OnlineAgentAlgorithm();
                    else if (useP5C2)
                        algorithm = new P5C2PrescribedAlgorithm();
                    else if (useP4B)
                        algorithm = new Cmd_06_ModularSlicing.DrlSlicingAlgorithm(
                            Cmd_06_ModularSlicing.SlicingConfig.P5AApiEndpoint,
                            "p4b_agent_no_fallback",
                            Cmd_06_ModularSlicing.SlicingConfig.P5AModelSha256,
                            true,
                            algorithmLabel);
                    else
                        algorithm = new Cmd_06_ModularSlicing.DrlSlicingAlgorithm();
                    var scoring = new Cmd_06_ModularSlicing.DefaultScoringStrategy();
                    var pipeline = new Cmd_06_ModularSlicing.ModularSlicingPipeline(doc, ui, algorithm, scoring);
                    _lastPipeline = pipeline;

                    var result = await pipeline.ExecuteRankedSchemesAsync(
                        isSpecialTransport, vertGap, slabGap,
                        steelGrade, steelPricePerKg, distanceKm, region);

                    // 启用导出按钮
                    this.Dispatcher.Invoke(() => { btnExport.IsEnabled = true; });

                    // 3. 仅将”写入 Document”的动作封入事务并在主线程极速执行
                    ui.RunInMainThread(() =>
                    {
                        using (new Transaction($"构件拆分 - {transportLabel}"))
                        {
                            TransManager.TransClose = true;
                            if (result.ApplyModifications != null)
                            {
                                result.ApplyModifications.Invoke();
                            }
                            TransManager.TransClose = false;
                            ui.RedrawAllViews();
                        }
                    });

                    // 4. 调用 cost_summary API 获取费用数据
                    string costSummary = "";
                    try
                    {
                        var sData = _lastPipeline.LastSchemeData;
                        if (sData != null)
                        {
                            var wallPanels = BuildWallPanelList(sData.WallStats);
                            var slabPanels = BuildSlabPanelList(sData.SlabStats);
                            var roundedWidths2 = new HashSet<int>();
                            foreach (var key in sData.WallStats.Keys)
                            {
                                var parts = key.Split('×');
                                if (parts.Length > 0 && double.TryParse(parts[0].Trim(), out double w))
                                    roundedWidths2.Add((int)Math.Round(w / 100.0) * 100);
                            }
                            foreach (var key in sData.SlabStats.Keys)
                            {
                                var parts = key.Split('×');
                                if (parts.Length > 0 && double.TryParse(parts[0].Trim(), out double w))
                                    roundedWidths2.Add((int)Math.Round(w / 100.0) * 100);
                            }
                            int moldSetCount = Math.Max(1, roundedWidths2.Count);
                            double prodDays = (sData.WallCount + sData.SlabCount) / 4.0;

                            // 从面板面积反推产量面积（替代建筑面积）
                            double totalPanelArea = 0.0;
                            foreach (var wp in wallPanels)
                                totalPanelArea += (double)wp["width"] * (double)wp["height"] * (int)wp["count"] / 1e6;
                            foreach (var sp in slabPanels)
                                totalPanelArea += (double)sp["width"] * (double)sp["length"] * (int)sp["count"] / 1e6;

                            var exportData = new
                            {
                                project_name = "项目",
                                region = region,
                                building_area_m2 = totalPanelArea,
                                wall_panels = wallPanels,
                                slab_panels = slabPanels,
                                total_wall_count = sData.WallCount,
                                total_slab_count = sData.SlabCount,
                                total_seams = sData.TotalSeams,
                                total_bolts = sData.BoltCount,
                                total_steel_plate_kg = sData.TotalSteelPlateKg,
                                mold_set_count = moldSetCount,
                                mold_ton_per_set = 10.0,  // 墙板平模~10T/套 (BOX 3D模具才42T)
                                mold_total_uses = sData.TotalSeams + sData.WallCount + sData.SlabCount,
                                transport_distance_km = distanceKm,
                                steel_grade = steelGrade,
                                daily_production_pcs = 4,
                                production_days = prodDays,
                            };
                            string json = Newtonsoft.Json.JsonConvert.SerializeObject(exportData);
                            var content2 = new StringContent(json, Encoding.UTF8, "application/json");
                            var resp2 = await httpClient.PostAsync($"{API_BASE}/api/cost_summary", content2);
                            string respStr2 = await resp2.Content.ReadAsStringAsync();
                            var costResult = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, object>>(respStr2);
                            if (costResult != null && costResult.TryGetValue("status", out var st) && st.ToString() == "success")
                            {
                                costSummary = FormatCostSummary(costResult);
                            }
                        }
                    }
                    catch (Exception ex) { costSummary = $"\n[费用汇总获取失败: {ex.Message}]"; }

                    // 5. 更新 UI 显示
                    this.Dispatcher.Invoke(() =>
                    {
                        txtDetails.Text = "算法模式：" + algorithmLabel + "\n" + result.Report + costSummary;
                        LoadingOverlay.Visibility = Visibility.Collapsed;
                        btnGenerate.IsEnabled = true;
                    });
                }
                catch (Exception ex)
                {
                    // 增加异常保底逻辑，防止子线程报错导致程序无限挂起
                    this.Dispatcher.Invoke(() =>
                    {
                        txtDetails.Text = $"[系统异常] 发生未处理的错误:\n{ex.Message}\n{ex.StackTrace}";
                        LoadingOverlay.Visibility = Visibility.Collapsed;
                        btnGenerate.IsEnabled = true;
                    });
                }
            }, null, false);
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
        private async void btnExport_Click(object sender, RoutedEventArgs e)
        {
            if (_lastPipeline == null || _lastPipeline.LastSchemeData == null)
            {
                MessageBox.Show("请先生成拆分方案。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var sData = _lastPipeline.LastSchemeData;
            try
            {
                btnExport.IsEnabled = false;
                btnExport.Content = "正在生成Excel...";

                // 收集墙板明细
                var wallPanels = BuildWallPanelList(sData.WallStats);
                var slabPanels = BuildSlabPanelList(sData.SlabStats);

                // 运输距离
                double.TryParse(txtDistance.Text, out double distKm);
                if (distKm <= 0) distKm = 100.0;

                // 钢号
                string steelGrade = "Q235B";
                switch (cmbSteelGrade.SelectedIndex)
                {
                    case 0: steelGrade = "Q235B"; break;
                    case 1: steelGrade = "Q355B"; break;
                    case 2: steelGrade = "Q390"; break;
                    case 3: steelGrade = "Q420"; break;
                }

                // 区域
                string region = "datong";
                if (cmbRegion.SelectedItem is System.Windows.Controls.ComboBoxItem item && item.Tag != null)
                    region = item.Tag.ToString();

                // 模具套数（按宽度归并到100mm级，模拟可调模具）
                var roundedWidths = new HashSet<int>();
                foreach (var key in sData.WallStats.Keys)
                {
                    var parts = key.Split('×');
                    if (parts.Length > 0 && double.TryParse(parts[0].Trim(), out double w))
                        roundedWidths.Add((int)Math.Round(w / 100.0) * 100);
                }
                foreach (var key in sData.SlabStats.Keys)
                {
                    var parts = key.Split('×');
                    if (parts.Length > 0 && double.TryParse(parts[0].Trim(), out double w))
                        roundedWidths.Add((int)Math.Round(w / 100.0) * 100);
                }
                int moldSetCount = Math.Max(1, roundedWidths.Count);

                // 工期估算（日产量4块）
                int dailyProd = 4;
                double prodDays = (sData.WallCount + sData.SlabCount) / (double)dailyProd;

                // 从面板面积反推产量面积
                double totalPanelArea = 0.0;
                foreach (var wp in wallPanels)
                    totalPanelArea += (double)wp["width"] * (double)wp["height"] * (int)wp["count"] / 1e6;
                foreach (var sp in slabPanels)
                    totalPanelArea += (double)sp["width"] * (double)sp["length"] * (int)sp["count"] / 1e6;

                var exportData = new
                {
                    project_name = "墙板结构项目",
                    region = region,
                    building_area_m2 = totalPanelArea,
                    wall_panels = wallPanels,
                    slab_panels = slabPanels,
                    total_wall_count = sData.WallCount,
                    total_slab_count = sData.SlabCount,
                    total_seams = sData.TotalSeams,
                    total_bolts = sData.BoltCount,
                    total_steel_plate_kg = sData.TotalSteelPlateKg,
                    mold_set_count = moldSetCount,
                    mold_ton_per_set = 10.0,  // 墙板平模~10T/套
                    mold_total_uses = sData.TotalSeams + sData.WallCount + sData.SlabCount,
                    transport_distance_km = distKm,
                    steel_grade = steelGrade,
                    daily_production_pcs = dailyProd,
                    production_days = prodDays,
                    work_teams = 1,
                };

                string json = Newtonsoft.Json.JsonConvert.SerializeObject(exportData);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await httpClient.PostAsync($"{API_BASE}/api/export_cost", content);
                string respStr = await response.Content.ReadAsStringAsync();
                var result = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, object>>(respStr);

                if (result != null && result.TryGetValue("status", out var status) && status.ToString() == "success")
                {
                    string b64 = result["base64"].ToString();
                    string filename = result.TryGetValue("filename", out var fn) ? fn.ToString() : "成本测算.xlsx";

                    var saveDlg = new SaveFileDialog
                    {
                        Filter = "Excel文件 (*.xlsx)|*.xlsx",
                        FileName = "",
                        InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
                    };
                    if (saveDlg.ShowDialog() == true)
                    {
                        byte[] fileBytes = Convert.FromBase64String(b64);
                        File.WriteAllBytes(saveDlg.FileName, fileBytes);
                        MessageBox.Show($"成本测算已导出到：\n{saveDlg.FileName}", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }
                else
                {
                    string msg = result != null && result.TryGetValue("message", out var m) ? m.ToString() : "未知错误";
                    MessageBox.Show($"导出失败：{msg}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导出异常：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                btnExport.IsEnabled = true;
                btnExport.Content = "导出成本测算";
            }
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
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

        private List<Dictionary<string, object>> BuildWallPanelList(Dictionary<string, int> stats)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var kvp in stats)
            {
                var parts = kvp.Key.Split('×');
                if (parts.Length >= 3)
                {
                    double.TryParse(parts[0].Trim(), out double w);
                    double.TryParse(parts[1].Trim(), out double h);
                    double.TryParse(parts[2].Replace("mm", "").Trim(), out double t);
                    list.Add(new Dictionary<string, object> {
                        {"width", w}, {"height", h}, {"thickness", t}, {"count", kvp.Value}
                    });
                }
            }
            return list;
        }

        private List<Dictionary<string, object>> BuildSlabPanelList(Dictionary<string, int> stats)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var kvp in stats)
            {
                var parts = kvp.Key.Split('×');
                if (parts.Length >= 3)
                {
                    double.TryParse(parts[0].Trim(), out double w);
                    double.TryParse(parts[1].Trim(), out double l);
                    double.TryParse(parts[2].Replace("mm", "").Trim(), out double t);
                    list.Add(new Dictionary<string, object> {
                        {"width", w}, {"length", l}, {"thickness", t}, {"count", kvp.Value}
                    });
                }
            }
            return list;
        }

        private string FormatCostSummary(Dictionary<string, object> result)
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("══════ 构件统计与成本汇总 ══════");
            sb.AppendLine();

            // JSON.NET 反序列化到 Dictionary<string,object> 时，嵌套对象是 JObject，数组是 JArray
            JObject ps = result["panel_stats"] as JObject;
            if (ps != null)
            {
                sb.AppendLine("■ 构件数量");
                sb.AppendLine($"  墙板: {ps["wall_total"]} 块  |  楼板: {ps["slab_total"]} 块  |  合计: {ps["total_panels"]} 块");
                sb.AppendLine($"  拼缝: {ps["total_seams"]} 道  |  螺栓: {ps["total_bolts"]} 套  |  钢板: {ps["total_steel_plate_kg"]} kg");
                sb.AppendLine();

                JArray wallSizes = ps["wall_sizes"] as JArray;
                if (wallSizes != null && wallSizes.Count > 0)
                {
                    sb.AppendLine("  墙板尺寸分布:");
                    foreach (var item in wallSizes)
                        sb.AppendLine($"    {item["size"]} mm — {item["count"]} 块");
                }
                JArray slabSizes = ps["slab_sizes"] as JArray;
                if (slabSizes != null && slabSizes.Count > 0)
                {
                    sb.AppendLine("  楼板尺寸分布:");
                    foreach (var item in slabSizes)
                        sb.AppendLine($"    {item["size"]} mm — {item["count"]} 块");
                }
            }

            JObject up = result["unit_prices"] as JObject;
            if (up != null)
            {
                sb.AppendLine();
                sb.AppendLine("■ 计价基准");
                sb.AppendLine($"  混凝土: {up["concrete_per_m3"]} 元/m³ | 钢筋: {up["rebar_per_ton"]} 元/T");
                sb.AppendLine($"  钢板: {up["steel_plate_per_kg"]} 元/kg | 螺栓: {up["bolt_per_set"]} 元/套");
                sb.AppendLine($"  生产人工: {up["prod_labor_per_m3"]} 元/m³ | 安装人工: {up["install_labor_per_m3"]} 元/m³");
            }

            JObject cb = result["cost_breakdown"] as JObject;
            JObject tt = result["totals"] as JObject;
            if (cb != null && tt != null)
            {
                sb.AppendLine();
                sb.AppendLine("■ 费用明细 (元/m²)");
                sb.AppendLine("  材料费:");
                sb.AppendLine($"    混凝土: {cb["concrete"]?.Value<double>(),8:F2}    钢筋: {cb["rebar"]?.Value<double>(),8:F2}");
                sb.AppendLine($"    钢板:   {cb["steel_plate"]?.Value<double>(),8:F2}    螺栓: {cb["bolts"]?.Value<double>(),8:F2}");
                sb.AppendLine($"    生产辅材: {cb["prod_aux"]?.Value<double>(),6:F2}    安装辅材: {cb["install_aux"]?.Value<double>(),6:F2}");
                sb.AppendLine($"  模具费:        {cb["mold"]?.Value<double>(),8:F2}");
                sb.AppendLine("  人工费:");
                sb.AppendLine($"    生产: {cb["production_labor"]?.Value<double>(),8:F2}    安装: {cb["installation_labor"]?.Value<double>(),8:F2}");
                sb.AppendLine($"  场地费:        {cb["site"]?.Value<double>(),8:F2}");
                sb.AppendLine($"  管理费:        {cb["management"]?.Value<double>(),8:F2}    运输: {cb["transport"]?.Value<double>(),8:F2}");
                sb.AppendLine($"  税金:          {cb["tax"]?.Value<double>(),8:F2}");
                sb.AppendLine("  ─────────────────────────────");
                sb.AppendLine($"  税前单价: {tt["pretax_per_m2"]?.Value<double>(),8:F2} 元/m²");
                sb.AppendLine($"  含税单价: {tt["withtax_per_m2"]?.Value<double>(),8:F2} 元/m²");
                sb.AppendLine($"  税前总价: {tt["pretax_total"]?.Value<double>():,0} 元");
                sb.AppendLine($"  含税总价: {tt["withtax_total"]?.Value<double>():,0} 元");
            }

            return sb.ToString();
        }

        protected override void OnClosed(EventArgs e) { _inst = null; base.OnClosed(e); }
    }
}
