using Axisnetextr;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

internal static class Program
{
    private static int Main(string[] args)
    {
        string repositoryRoot = args.Length > 0 ? Path.GetFullPath(args[0]) : FindRepositoryRoot();
        string openSeesPath = args.Length > 1 ? Path.GetFullPath(args[1]) : @"F:\opensees\tcleditor\bin\OpenSees.exe";
        string artifactRoot = Path.Combine(repositoryRoot, "tests", "Axisnetextr.RunGateTests", "artifacts");

        try
        {
            Require(File.Exists(openSeesPath), "找不到 OpenSees: " + openSeesPath);
            Directory.CreateDirectory(artifactRoot);

            TestStructuralModelGate();
            TestConnectionWorkflowRules();
            TestStructuralConnectionAudit();
            TestStructuralAnalysisOptions();
            TestStructuralDemandEnvelope(artifactRoot);
            TestStructuralSectionForceEnvelope(artifactRoot);
            TestProductionStructuralStabilityContract(repositoryRoot);
            TestUniqueRunDirectories(artifactRoot);
            TestProductionModalStatusBlock(repositoryRoot, openSeesPath, artifactRoot);
            TestSuccessfulRun(repositoryRoot, openSeesPath, artifactRoot);
            TestZeroResponseIsValid(repositoryRoot, openSeesPath, artifactRoot);
            TestFailedRun(repositoryRoot, openSeesPath, artifactRoot);
            TestStabilityFailureStatus(artifactRoot);
            TestMalformedNumericOutput(repositoryRoot, openSeesPath, artifactRoot);
            TestEmptyOutput(repositoryRoot, openSeesPath, artifactRoot);

            Console.WriteLine("PASS: OpenSeesRunGate 全部回归测试通过。");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            return 1;
        }
    }

    private static void TestConnectionWorkflowRules()
    {
        double value;
        foreach (var text in new[] { "", "abc", "NaN", "Infinity", "-1", "0", "1e9999" })
            Require(!ConnectionWorkflowRules.TryPositiveDimension(text, out value), "Invalid layout dimension accepted: " + text);
        Require(ConnectionWorkflowRules.TryPositiveDimension("190", out value) && value == 190, "Valid dimension rejected");
        Require(!ConnectionWorkflowRules.IsWallAssemblyPlate("", ""), "Step 9 plate ownership");
        Require(!ConnectionWorkflowRules.IsWallAssemblyPlate(null, null), "Legacy step 9 plate ownership");
        Require(ConnectionWorkflowRules.IsWallAssemblyPlate("wall-1", "roof-1"), "Roof plate must survive step 9");
        Require(ConnectionWorkflowRules.IsWallAssemblyPlate("wall-1", ""), "Legacy wall plate must survive step 9");
        Require(ConnectionWorkflowRules.IsWallAssemblyPlate("", "door-opening-1"), "Incomplete metadata must not cause deletion");
        Require(ConnectionWorkflowRules.CheckHoleRows(190, 50, 20, "plate") == null, "Default hole layout rejected");
        Require(ConnectionWorkflowRules.CheckHoleRows(119, 50, 20, "plate") != null, "Overlapping rows accepted");
        Require(ConnectionWorkflowRules.CheckHoleRows(120, 50, 20, "plate") == null, "Geometric boundary rejected");
        Require(ConnectionWorkflowRules.CheckHoleRows(190, 5, 20, "plate") != null, "Hole crossing edge accepted");
    }

    private static void TestStructuralDemandEnvelope(string artifactRoot)
    {
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        string responseFile = Path.Combine(runDirectory, "wall_shell_forces.txt");
        var row1 = new string[48];
        var row2 = new string[48];
        for (int i = 0; i < 48; i++) { row1[i] = "0"; row2[i] = "0"; }
        row1[0] = "-10";
        row2[0] = "8";
        row2[24 + 5] = "25";
        File.WriteAllLines(responseFile, new[] { string.Join(" ", row1), string.Join(" ", row2) });

        var mappings = new[]
        {
            new StructuralElementResultMapEntry { OpenSeesElementId = 7, SourceElementUid = "wall-a", SourceElementType = "wall", ResponseFile = "wall_shell_forces.txt", NodeCount = 4,
                NodeIds = new System.Collections.Generic.List<int> { 1, 2, 3, 4 }, NodeCoordinates = new System.Collections.Generic.List<double> { 0,0,0, 1,0,0, 1,1,0, 0,1,0 } },
            new StructuralElementResultMapEntry { OpenSeesElementId = 8, SourceElementUid = "wall-a", SourceElementType = "wall", ResponseFile = "wall_shell_forces.txt", NodeCount = 4,
                NodeIds = new System.Collections.Generic.List<int> { 5, 6, 7, 8 }, NodeCoordinates = new System.Collections.Generic.List<double> { 0,0,0, 1,0,0, 1,1,0, 0,1,0 } }
        };
        StructuralDemandEnvelopePackage package = StructuralDemandEnvelopeBuilder.Build(runDirectory, mappings);
        Require(package.Components.Count == 1, "同一 EasyBIM 构件的多个 OpenSees 单元未正确聚合。");
        Require(package.Components[0].MaxAbsFx.Value == -10, "有符号绝对最大 Fx 包络错误。");
        Require(package.Components[0].MaxAbsMz.Value == 25, "Mz 包络或单元列偏移错误。");
        Require(package.Components[0].MaxAbsMz.OpenSeesElementId == 8 && package.Components[0].MaxAbsMz.StaticStep == 2,
            "包络控制单元/步没有保留追踪信息。");
        Require(package.Components[0].LocalElementResponses.Count == 2, "单元局部响应没有逐单元保留。");
        Require(package.Components[0].LocalElementResponses[0].MaxAbsLocalFx.Value == -10,
            "全局节点广义力到局部坐标的转换错误。");

        File.WriteAllText(Path.Combine(runDirectory, OpenSeesRunGate.StatusFileName),
            "schema_version=1\nstatus=passed\nanalyze_return_code=0\nmessage=ok\n");
        File.WriteAllLines(Path.Combine(runDirectory, "displacement.txt"), new[] { "0 0 0", "0 0 0" });
        File.WriteAllLines(Path.Combine(runDirectory, "baseReaction.txt"), new[] { "0 0 0", "0 0 0" });
        var expected = new[] { new OpenSeesElementResponseExpectation { FileName = "wall_shell_forces.txt", ElementCount = 2, ComponentsPerElement = 24 } };
        OpenSeesRunValidation validation = OpenSeesRunGate.Validate(runDirectory, 0, 1, 1, 0, 2, 0, expected);
        Require(validation.Passed, "壳单元响应 G1 契约未通过: " + validation.ErrorInfo);
    }

    private static void TestProductionStructuralStabilityContract(string repositoryRoot)
    {
        string source = File.ReadAllText(Path.Combine(repositoryRoot, "K-OpenSeesExport.cs"), Encoding.UTF8);
        Require(source.Contains("1 2 3 4 5 6;  # 下层墙顶→上层墙底(兼容连续墙)"),
            "生产导出器未保留无显式连接时的上下层墙连续兼容路径。");
        Require(source.Contains("HasExplicitConnection(bestLowerWallUid, wall.UniqueId)"),
            "生产导出器未在上下墙存在显式连接时阻止刚性旁路。");
        Require(source.Contains("component_uid + rounded_xyz"),
            "OpenSees 节点身份未包含 EasyBIM 构件 UID。");
        Require(source.Contains("connection_topology_g0c.json") && source.Contains("opensees_node_map.json"),
            "G0-C 连接拓扑或节点映射审计文件未生成。");
        Require(!source.Contains("element ShellMITC3"), "生产导出器仍在使用当前求解器不支持的 ShellMITC3。 ");
        Require(source.Contains("inserted_wall_grid_node") && source.Contains("inserted_slab_grid_node"),
            "连接投影节点未使用墙板/楼板多连接网格。");
        Require(source.Contains("G0C_COMPONENT_NODE_OUTSIDE_SHELL"),
            "G0-C 未阻止游离于壳单元之外的构件节点。");
        Require(source.Contains("G0C_COMPONENT_GRAPH_UNSUPPORTED") && source.Contains("FindComponentsUnreachableFromFoundation"),
            "G0-C 未校验显式连接构件图到基础的可达性。");
        Require(source.Contains("pre_solve_connection_audit.json")
            && source.Contains("G0C_WALL_LIMB_AUDIT_FAILED")
            && source.Contains("ConnectionAuditIssues"),
            "墙肢级连接审计、求解硬门或3D问题标记尚未接入生产流程。");
        Require(source.Contains("已检测到钢板-螺栓连接：水平滑移与转动仅由显式弹簧控制，不生成跨构件刚性旁路")
            && source.Contains("该接触不约束水平自由度和转角"),
            "显式钢板连接模式仍可能生成构件间隐式刚接。");
        Require(source.Contains("shellMeshNodes.Contains(n.NodeId)"),
            "基础边界未限制在真实构件壳网格节点。");
        Require(source.Contains("equalDOF {0} {1}  1 2 3 4 5 6")
            && !source.Contains("fix {0}  0 0 0 1 1 1"),
            "显式连接端未完整传递壳节点转角，或仍错误固定连接节点转动自由度。");
        Require(source.Contains("ApplyBoltGroupRotationalStiffness")
            && source.Contains("condensed_bolt_group_small_rotation")
            && source.Contains("G0C_ROTATIONAL_STIFFNESS_INVALID"),
            "钢板中心弹簧未建立可审计的螺栓群凝聚转动刚度与 G0-C 门禁。");
        Require(source.Contains("-dir 1 2 3 4 5 6 -orient")
            && source.Contains("Kr1_Nmm_per_rad"),
            "连接单元未在局部坐标下启用六向本构，或审计文件未记录转动刚度。");
        string optionsSource = File.ReadAllText(Path.Combine(repositoryRoot, "StructuralAnalysisOptions.cs"), Encoding.UTF8);
        string setupXaml = File.ReadAllText(Path.Combine(repositoryRoot, "StructuralAnalysisSetupWindow.xaml"), Encoding.UTF8);
        Require(source.Contains("ELASTIC_DESIGN") && optionsSource.Contains("NONLINEAR_RESEARCH")
            && source.Contains("承载力在结果阶段验算"),
            "设计分析与非线性连接研究模式未分离，配筋工况可能被连接屈服数值中断。");
        Require(optionsSource.Contains("ConnectionConstitutiveMode") && setupXaml.Contains("cmbConnectionMode"),
            "连接本构模式未进入参数对象或参数设置窗口。");
        Require(source.Contains("ConnectionCapacityData") && source.Contains("axialDemand / fc")
            && source.Contains("Math.Sqrt(shearSquared) / vu")
            && !source.Contains("double capL = 50000, capS = 30000, capSt = 40000"),
            "连接结果仍未按逐连接真实 Fc/Vu 和局部方向计算利用率。");
        Require(source.Contains("GetWallStoryDriftEnvelopes")
            && source.Contains("topDisp[component] - bottomDisp[component]")
            && !source.Contains("data.DriftRatio = data.MaxHorizDisp / data.MaxWallHeight"),
            "层间位移角仍可能由全楼最大绝对位移除以单片墙高得到。");
        string resultWindowSource = File.ReadAllText(Path.Combine(repositoryRoot, "StructuralAnalysisWindow.xaml.cs"), Encoding.UTF8);
        Require(resultWindowSource.Contains("actualDriftDenominator")
            && resultWindowSource.Contains("逐连接 Fc/Vu")
            && !resultWindowSource.Contains("承载力50kN"),
            "结果窗口仍显示旧位移角算法或固定连接容量说明。");
        Require(source.Contains("LShapedPlateSprings = exporter.LShapedPlateCount - exporter.SkippedLs")
            && resultWindowSource.Contains("_data.LShapedPlateSprings")
            && source.Contains("connectionType=\"wall_wall_corner\"")
            && source.Contains("isShearOnly = false, axialDirection=1"),
            "转角 L 板未单独计数，或墙—墙连接仍未区分法向与剪切本构。");
        Require(source.Contains("EASYBIM_PROGRESS|72") && source.Contains("EASYBIM_PROGRESS|84"),
            "OpenSees 静力/模态阶段未输出机器可读进度标记。");
        Require(source.Contains("var shellNodePos=") && source.Contains("var wallCells=")
            && source.Contains("var slabCells=") && source.Contains("makeShell(wallCells")
            && source.Contains("visualIds=[...new Set(wallCells.flat().concat(slabCells.flat()))]")
            && source.Contains("var ni=d.ids[k]-1")
            && !source.Contains("var nOff=d.i*4"),
            "振型 3D 显示未按实际 OpenSees 壳单元及节点号建立，洞口或节点振型可能再次错配。");
        Require(source.Contains("pos.setXYZ(k,d.base[k*3]+ux*amp")
            && !source.Contains("d.m2.position.set(d.mx+ax*amp")
            && !source.Contains("sd.m.position.set(ax*amp"),
            "振型 3D 显示仍在按构件平均位移做刚体平移，未逐壳节点绘制真实振型。");
        Require(source.Contains("IsWallCellInsideHole")
            && source.Contains("G0H_CONNECTION_INSIDE_OPENING")
            && source.Contains("WallShellVisualCells.Add"),
            "墙壳网格尚未将门窗洞口边界纳入划分，或显示网格未与计算网格同源。");
        Require(source.Contains("bool usedByShell = false")
            && source.Contains("wallNodes[wall.UniqueId] = new int[4]")
            && source.Contains("usedByShell && !IsStrictlyInsideWallHole"),
            "墙洞口边缘仍可能预生成没有任何壳单元使用的自由孤立节点。");
        Require(source.Contains("WallBottomBearingParameters")
            && source.Contains("G0V_WALL_BOTTOM_BEARING_ABSENT")
            && source.Contains("UpperT = upperT"),
            "落地洞口切到墙端时，承压点未移动到实际墙肢边界。");
        Require(source.Contains("G0V_UPPER_WALL_SUPPORT_INCOMPLETE")
            && source.Contains("vertical_bearing_contact")
            && source.Contains("equalDOF {0} {1}  3;")
            && source.Contains("SupportType = \"slab\"")
            && source.Contains("G0V_SLAB_SUPPORT_NODE_MISSING"),
            "上层墙底—楼板竖向承压路径未建立或未接受完整性门禁检查。");
        Require(File.Exists(Path.Combine(repositoryRoot, "StructuralAnalysisProgressWindow.xaml")),
            "结构计算进度窗口未加入生产项目。");
        string wallSlabLayoutSource = File.ReadAllText(Path.Combine(repositoryRoot, "J-WallSlabJoint.cs"), Encoding.UTF8);
        string openSeesExportSource = File.ReadAllText(Path.Combine(repositoryRoot, "K-OpenSeesExport.cs"), Encoding.UTF8);
        string connectionAuditSource = File.ReadAllText(Path.Combine(repositoryRoot, "StructuralConnectionAudit.cs"), Encoding.UTF8);
        string slabLayoutSource = File.ReadAllText(Path.Combine(repositoryRoot, "I-SlabBoltLayout.cs"), Encoding.UTF8);
        Require(wallSlabLayoutSource.Contains("HoleBelongsToWall")
            && wallSlabLayoutSource.Contains("普通墙肢连接不得落入洞口")
            && wallSlabLayoutSource.Contains("eligibleSegs")
            && !wallSlabLayoutSource.Contains("if (!h.IsDoor) continue"),
            "墙—板—墙布置仍可能忽略窗洞、落入洞口或在短墙无安全墙肢时强制错误回退。");
        Require(wallSlabLayoutSource.Contains("AddThroughAssembly")
            && wallSlabLayoutSource.Contains("AssemblyDoubleInterstory")
            && wallSlabLayoutSource.Contains("AddRoofAssembly")
            && wallSlabLayoutSource.Contains("BuildConnectionStationOffsets")
            && wallSlabLayoutSource.Contains("completedThroughUpperWalls")
            && wallSlabLayoutSource.Contains("foreach (var planned in interfaceOffsets)")
            && wallSlabLayoutSource.Contains("assignedUpperOffsets.Add(planned.Index)")
            && wallSlabLayoutSource.Contains("alignmentRepairs++")
            && wallSlabLayoutSource.Contains("FindUpperWallAtPoint")
            && wallSlabLayoutSource.Contains("BuildUpperWallInterfaceOffsets")
            && wallSlabLayoutSource.Contains("BuildDoorLimbCenteredOffsets")
            && wallSlabLayoutSource.Contains("interfaceOffsets")
            && wallSlabLayoutSource.Contains("每个上层站位只生成一次"),
            "墙—板—墙连接尚未把内侧L板和外侧直板作为不可拆分对穿组件，或未适配上下层错缝划分。");
        Require(wallSlabLayoutSource.Contains("WALL_SLAB_LAYOUT_V16_WIDE_ROOF_SLAB_QUARTERS")
            && wallSlabLayoutSource.Contains("正常层间节点在当前下层墙板的整墙 1/4、3/4 站位直接生成")
            && wallSlabLayoutSource.Contains("带门洞时不使用普通墙的 1/4、3/4 双站位")
            && wallSlabLayoutSource.Contains("BuildWideTransportSlabQuarterOffsets")
            && wallSlabLayoutSource.Contains("bool wideTransportWall = wLen > 2700.0 + 1.0")
            && wallSlabLayoutSource.Contains("顶层墙，均按相邻每块楼板与墙板的有效重合段1/4、3/4布置")
            && wallSlabLayoutSource.Contains("wLen > 2700.0 + 1.0")
            && wallSlabLayoutSource.Contains("超宽墙板按“每块相邻楼板”配置站位")
            && wallSlabLayoutSource.Contains("wallLength / 4.0")
            && wallSlabLayoutSource.Contains("3.0 * wallLength / 4.0")
            && wallSlabLayoutSource.Contains("interstoryWallSlabWall")
            && wallSlabLayoutSource.Contains("requireHundredClearance ? 100.0 : 0.0")
            && wallSlabLayoutSource.Contains("HasPlateCollisionClearance")
            && wallSlabLayoutSource.Contains("slabSeamCollisionZones")
            && wallSlabLayoutSource.Contains("territoryLeft")
            && wallSlabLayoutSource.Contains("territoryRight")
            && wallSlabLayoutSource.Contains("shortOffsets.Count < 2")
            && wallSlabLayoutSource.Contains("&& !completedThroughUpperWalls.Contains(w.UniqueId)"),
            "墙—板—墙主布置仍可能被上层全局补布取代，存在下层墙板漏连或站位聚集回归风险。");
        Require(wallSlabLayoutSource.Contains("BuildDoorOpeningBridgeOffsets")
            && wallSlabLayoutSource.Contains("AddDoorOpeningBridgeAssembly")
            && wallSlabLayoutSource.Contains("AssemblyDoorOpeningBridge")
            && wallSlabLayoutSource.Contains("openingInner == null || openingOuter == null")
            && wallSlabLayoutSource.Contains("double target = 0.5 * (doorStart + doorEnd)")
            && wallSlabLayoutSource.Contains("板下左右L板")
            && wallSlabLayoutSource.Contains("一块连续直钢板"),
            "门洞投影处尚未按双侧楼板规则生成板下左右L板和板面连续钢板。");
        Require(connectionAuditSource.Contains("door_opening_double_slab")
            && connectionAuditSource.Contains("G0C_DOOR_OPENING_BRIDGE_MAPPING_MISMATCH")
            && openSeesExportSource.Contains("StructuralConnectionAudit.MinimumWallBaseConnectionCount")
            && StructuralConnectionAudit.MinimumWallBaseConnectionCount(899.9) == 1
            && StructuralConnectionAudit.MinimumWallBaseConnectionCount(900.0) == 2,
            "门洞跨洞组件或普通双站位规则尚未进入OpenSees求解前连接审计。");
        Require(wallSlabLayoutSource.Contains("wallLength / 3.0")
            && wallSlabLayoutSource.Contains("2.0 * wallLength / 3.0")
            && wallSlabLayoutSource.Contains("openingMargin = plateHalfWidth + 100.0")
            && wallSlabLayoutSource.Contains("hasInnerSlab ^ hasOuterSlab")
            && wallSlabLayoutSource.Contains("AddCoverPlate(v, pExterior")
            && wallSlabLayoutSource.Contains("AddDoubleSidedRoofSlabPlate")
            && wallSlabLayoutSource.Contains("AddSingleSidedRoofCover")
            && wallSlabLayoutSource.Contains("plate.CenterGap = wallThickness")
            && wallSlabLayoutSource.Contains("double coverLength = l")
            && !wallSlabLayoutSource.Contains("l + wallThickness"),
            "墙—板—墙连接未落实普通层间1/4、3/4目标站位、楼板拼缝避让或顶层板面/外墙面双盖板。");
        Require(wallSlabLayoutSource.Contains("bool quickMode = true")
            && wallSlabLayoutSource.Contains("bool incremental = false")
            && wallSlabLayoutSource.Contains("BuildLayoutSignature")
            && wallSlabLayoutSource.Contains("HasCompleteThroughAssembly")
            && wallSlabLayoutSource.Contains("GenerateDetailedSolids"),
            "墙—板—墙连接尚未实现快速逻辑布置、几何签名增量更新或按需精细实体生成。");
        string lPlateSource = File.ReadAllText(Path.Combine(repositoryRoot, "EbVerticalLPlate.cs"), Encoding.UTF8);
        string straightPlateSource = File.ReadAllText(Path.Combine(repositoryRoot, "EbStraightPlate.cs"), Encoding.UTF8);
        string coverPlateSource = File.ReadAllText(Path.Combine(repositoryRoot, "EbCoverPlate.cs"), Encoding.UTF8);
        string slabPlateSource = File.ReadAllText(Path.Combine(repositoryRoot, "EbSlabPlate.cs"), Encoding.UTF8);
        Require(lPlateSource.Contains("LightweightMode")
            && lPlateSource.Contains("ConnectionRole")
            && straightPlateSource.Contains("LightweightMode")
            && coverPlateSource.Contains("LightweightMode")
            && slabPlateSource.Contains("LightweightMode")
            && lPlateSource.Contains("if (LightweightMode && !includeLightweight) return solids;")
            && straightPlateSource.Contains("if (LightweightMode && !includeLightweight) return solids;")
            && lPlateSource.Contains("GetCutSolids3D() { return BuildCutSolids3D(false); }")
            && straightPlateSource.Contains("GetCutSolids3D() { return BuildCutSolids3D(false); }")
            && lPlateSource.Contains("GetDrawingCutSolids3D() { return BuildCutSolids3D(true); }")
            && straightPlateSource.Contains("GetDrawingCutSolids3D() { return BuildCutSolids3D(true); }"),
            "连接构件尚未支持免布尔切孔的轻量实体，快速布置仍可能执行高成本实体运算。");
        string wallSlabPanelXaml = File.ReadAllText(Path.Combine(repositoryRoot, "PlugIn_WallSlabJoint.xaml"), Encoding.UTF8);
        var jointCommands=System.Xml.Linq.XDocument.Parse(wallSlabPanelXaml).Descendants()
            .Where(x=>x.Name.LocalName=="Button").ToList();
        bool HasJointCommand(string key)=>jointCommands.Any(x=>
            (string)x.Attribute(System.Xml.Linq.XName.Get("Name","http://schemas.microsoft.com/winfx/2006/xaml"))==key &&
            (string)x.Attribute("Click")==key+"_Click" && !string.IsNullOrWhiteSpace((string)x.Attribute("Content")) &&
            (string)x.Attribute("Visibility")!="Collapsed");
        Require(HasJointCommand("btnGenerate") && HasJointCommand("btnIncremental") && HasJointCommand("btnDetailed"),
            "墙—板连接界面未提供快速、增量和按需精细化入口。");
        Require(slabLayoutSource.Contains("if (isOpening) continue")
            && slabLayoutSource.Contains("HoleBelongsToWall")
            && slabLayoutSource.Contains("IsPlateFootprintNearWall")
            && slabLayoutSource.Contains("if (hasLowerWall || hasUpperWall)")
            && slabLayoutSource.Contains("TryReservePlate")
            && slabLayoutSource.Contains("OrientedRectanglesOverlap"),
            "楼板拼缝连接未把门窗洞口设为严格禁布区或洞口宿主匹配仍不可靠。");
        Require(wallSlabLayoutSource.Contains("SlabPlateConflictsWithWallInterface")
            && wallSlabLayoutSource.Contains("foreach (EbSlabPlate plate in conflictingSlabPlates)")
            && wallSlabLayoutSource.Contains("doc.RemoveElement(plate)")
            && wallSlabLayoutSource.Contains("allPlatesGlobal.RemoveAll(p => removedIds.Contains(p.UniqueId))"),
            "墙—板连接生成前未主动清除侵入连接带的既有楼板拼缝钢板。 ");
        Require(source.Contains("G0M_MESH_COMPLEXITY_EXCEEDED")
            && source.Contains("MaxShellNodesPerComponent")
            && source.Contains("MinMeshControlSpacingMm")
            && source.Contains("analysis_exception.log")
            && source.Contains("RefineAxisValues(mesh.Z, 1.0, options.ShellMeshMaxSizeMm"),
            "OpenSees 导出尚未设置网格复杂度/最小控制线间距门禁，异常模型可能再次耗尽内存且缺少诊断堆栈。");
        Require(source.Contains("WriteHorizontalFloorMasses")
            && source.Contains("distributed-horizontal-with-1e-6-vertical-stabilizer")
            && source.Contains("mass {0} {1:R} {1:R} {2:R} 0.0 0.0 0.0")
            && source.Contains("不再按500mm伪楼层分组")
            && !source.Contains("Math.Round(position[2] / 500.0) * 500.0"),
            "水平抗震模态仍可能使用三向连续壳质量，或等效地震力仍把墙身网格带误当成楼层。");
        Require(source.Contains("Z仅为1e-6数值稳定质量")
            && source.Contains("质量归集不守恒"),
            "壳材料质量未与楼层水平集中质量解耦，或缺少质量守恒门禁。");
        Require(source.Contains("modal_quality_audit.json")
            && source.Contains("top_1_percent_energy_ratio")
            && source.Contains("hotspot_owner_uid")
            && source.Contains("dominant_owner_energy_ratio"),
            "局部振型尚未输出可追踪到 EasyBIM 构件 UID 的模态热点审计包。");
        Require(source.Contains("wall_slab_cover")
            && source.Contains("coverPlates.Add")
            && source.Contains("declared_wall_and_roof_slab"),
            "顶层盖板仍未进入OpenSees弹簧、构件映射和连接审计。 ");
        int stabilityIndex = source.IndexOf("G1-S 初始刚度稳定性检查", StringComparison.Ordinal);
        int analyzeIndex = source.IndexOf("set ok [analyze", StringComparison.Ordinal);
        Require(stabilityIndex >= 0 && analyzeIndex > stabilityIndex, "初始刚度稳定性检查没有位于静力 analyze 之前。");
    }

    private static void TestStructuralSectionForceEnvelope(string artifactRoot)
    {
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        string[] row1 = new string[64];
        string[] row2 = new string[64];
        for (int i = 0; i < 64; i++) { row1[i] = "0"; row2[i] = "0"; }
        row1[0] = "-12.5";             // element 21, gp1, Nx
        row2[32 + 3 * 8 + 4] = "45";  // element 22, gp4, My
        File.WriteAllLines(Path.Combine(runDirectory, "wall_shell_section_forces.txt"),
            new[] { string.Join(" ", row1), string.Join(" ", row2) });
        var mappings = new[]
        {
            new StructuralElementResultMapEntry { OpenSeesElementId = 21, SourceElementUid = "wall-x", SourceElementType = "wall", OpenSeesElementType = "ShellMITC4", SectionResponseFile = "wall_shell_section_forces.txt", IntegrationPointCount = 4, SectionComponentsPerPoint = 8 },
            new StructuralElementResultMapEntry { OpenSeesElementId = 22, SourceElementUid = "wall-x", SourceElementType = "wall", OpenSeesElementType = "ShellMITC4", SectionResponseFile = "wall_shell_section_forces.txt", IntegrationPointCount = 4, SectionComponentsPerPoint = 8 }
        };
        StructuralSectionForceEnvelopePackage package = StructuralSectionForceEnvelopeBuilder.Build(runDirectory, mappings);
        Require(package.Components.Count == 1 && package.Components[0].Elements.Count == 2,
            "壳截面力没有按来源构件和单元正确聚合。");
        Require(package.Components[0].MaxAbsNx.Value == -12.5,
            "壳截面 Nx 有符号包络错误。");
        Require(package.Components[0].MaxAbsMy.Value == 45
            && package.Components[0].MaxAbsMy.OpenSeesElementId == 22
            && package.Components[0].MaxAbsMy.IntegrationPoint == 4
            && package.Components[0].MaxAbsMy.StaticStep == 2,
            "壳截面 My 控制位置追踪错误。");
    }

    private static void TestStabilityFailureStatus(string artifactRoot)
    {
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        File.WriteAllText(Path.Combine(runDirectory, OpenSeesRunGate.StatusFileName),
            "schema_version=1\nstatus=stability_failed\nanalyze_return_code=-21\nmessage=near-zero mode\n",
            new UTF8Encoding(false));
        OpenSeesRunValidation validation = OpenSeesRunGate.Validate(runDirectory, 12, 10, 2, 0, 10, 6);
        Require(!validation.Passed && validation.IssueCode == "G1_STABILITY_FAILED",
            "稳定性失败没有映射为 G1_STABILITY_FAILED。");
    }

    private static void TestStructuralAnalysisOptions()
    {
        StructuralAnalysisOptions defaults = StructuralAnalysisOptions.CreateDefault("OpenSees.exe");
        Require(defaults.Validate().Count == 0, "默认结构计算参数未通过校验。");
        Require(defaults.ModeCount == 20 && defaults.TimeoutSeconds == 180,
            "正式判定默认值应为 20 阶模态和 180 秒最短超时。");
        int adaptiveTimeout = defaults.ResolveEffectiveTimeoutSeconds(9128, 6634);
        Require(adaptiveTimeout > defaults.TimeoutSeconds && adaptiveTimeout <= 1800,
            "大型壳模型没有获得有限的自适应求解时限。");
        Require(Math.Abs(defaults.ResolveAlphaMax(1) - 0.32) < 1e-12, "一级自动 αmax 错误。");
        Require(Math.Abs(defaults.ResolveAlphaMax(3) - 0.08) < 1e-12, "三级自动 αmax 错误。");
        defaults.AlphaMaxOverride = 0.12;
        Require(Math.Abs(defaults.ResolveAlphaMax(1) - 0.12) < 1e-12, "αmax 用户覆盖未生效。");

        defaults.StaticSteps = 0;
        defaults.ModeCount = 61;
        defaults.ShellMeshMaxSizeMm = 50;
        defaults.ConvergenceTolerance = double.NaN;
        Require(defaults.Validate().Count >= 4, "非法求解参数未被拒绝。");
    }

    private static void TestStructuralConnectionAudit()
    {
        var walls = new[]
        {
            new StructuralConnectionAuditWallInput { WallUid="lower", IsFoundationWall=true },
            new StructuralConnectionAuditWallInput { WallUid="upper", HasVerticalBearing=true,
                BaseLateralConnectionCount=2, RecommendedBaseConnectionCount=2, MarkerZ=3000 }
        };
        var assemblies = new[]
        {
            new StructuralConnectionAuditAssemblyInput { AssemblyId="asm-1", SourceWallUid="lower",
                UpperWallUid="upper", MetadataConsistent=true, SourceLPlateCount=2, SourceStraightPlateCount=1 }
        };
        var connections = new List<StructuralConnectionAuditConnectionInput>
        {
            new StructuralConnectionAuditConnectionInput { ConnectionUid="l-low", ConnectionType="wall_slab_lplate",
                AssemblyId="asm-1", SideAUid="lower", SideBUid="slab", X=0, Y=100, Z=2900 },
            new StructuralConnectionAuditConnectionInput { ConnectionUid="l-up", ConnectionType="wall_slab_lplate",
                AssemblyId="asm-1", SideAUid="upper", SideBUid="slab", X=0, Y=100, Z=3000 },
            new StructuralConnectionAuditConnectionInput { ConnectionUid="straight", ConnectionType="wall_wall_straight",
                AssemblyId="asm-1", SideAUid="lower", SideBUid="upper", X=0, Y=-100, Z=2950 }
        };
        Require(StructuralConnectionAudit.Validate(walls, assemblies, connections).Passed,
            "完整的墙—板—墙对穿组件未通过墙肢级审计。");

        var doubleAssembly = new[]
        {
            new StructuralConnectionAuditAssemblyInput { AssemblyId="double_side_interstory:a", AssemblyType="double_side_interstory",
                SourceWallUid="lower", UpperWallUid="upper", MetadataConsistent=true, SourceLPlateCount=4 }
        };
        var doubleConnections = new List<StructuralConnectionAuditConnectionInput>();
        for (int i=0;i<4;i++) doubleConnections.Add(new StructuralConnectionAuditConnectionInput
        {
            ConnectionUid="double-l-"+i, ConnectionType="wall_slab_lplate", AssemblyId="double_side_interstory:a",
            SideAUid=i<2?"lower":"upper", SideBUid=i%2==0?"slab-a":"slab-b", X=i*20, Y=200, Z=2950+i
        });
        Require(StructuralConnectionAudit.Validate(walls, doubleAssembly, doubleConnections).Passed,
            "双侧楼板4块L板组件未通过类型化审计。");

        var roofAssembly = new[]
        {
            new StructuralConnectionAuditAssemblyInput { AssemblyId="single_side_roof:a", AssemblyType="single_side_roof",
                SourceWallUid="upper", MetadataConsistent=true, SourceLPlateCount=1, SourceCoverPlateCount=2 }
        };
        var roofConnections = new List<StructuralConnectionAuditConnectionInput>
        {
            new StructuralConnectionAuditConnectionInput { ConnectionUid="roof-l", ConnectionType="wall_slab_lplate",
                AssemblyId="single_side_roof:a", SideAUid="upper", SideBUid="roof", X=20, Y=300, Z=5900 },
            new StructuralConnectionAuditConnectionInput { ConnectionUid="roof-cover", ConnectionType="wall_slab_cover",
                AssemblyId="single_side_roof:a", SideAUid="upper", SideBUid="roof", X=20, Y=300, Z=6000 },
            new StructuralConnectionAuditConnectionInput { ConnectionUid="roof-wall-cover", ConnectionType="wall_slab_cover",
                AssemblyId="single_side_roof:a", SideAUid="upper", SideBUid="roof", X=-20, Y=300, Z=5700 }
        };
        Require(StructuralConnectionAudit.Validate(walls, roofAssembly, roofConnections).Passed,
            "顶层板下L板+板面盖板组件未通过类型化审计。");

        var doorBridgeAssembly = new[]
        {
            new StructuralConnectionAuditAssemblyInput { AssemblyId="door_opening_double_slab:a",
                AssemblyType="door_opening_double_slab", SourceWallUid="lower", UpperWallUid="upper",
                MetadataConsistent=true, SourceLPlateCount=2, SourceCoverPlateCount=1 }
        };
        var doorBridgeConnections = new List<StructuralConnectionAuditConnectionInput>
        {
            new StructuralConnectionAuditConnectionInput { ConnectionUid="door-l-a", ConnectionType="wall_slab_lplate",
                AssemblyId="door_opening_double_slab:a", SideAUid="lower", SideBUid="slab-a", X=100, Y=400, Z=2900 },
            new StructuralConnectionAuditConnectionInput { ConnectionUid="door-l-b", ConnectionType="wall_slab_lplate",
                AssemblyId="door_opening_double_slab:a", SideAUid="lower", SideBUid="slab-b", X=100, Y=-400, Z=2900 },
            new StructuralConnectionAuditConnectionInput { ConnectionUid="door-slab", ConnectionType="slab_slab_plate",
                AssemblyId="door_opening_double_slab:a", SideAUid="slab-a", SideBUid="slab-b", X=100, Y=0, Z=3000 }
        };
        Require(StructuralConnectionAudit.Validate(walls, doorBridgeAssembly, doorBridgeConnections).Passed,
            "门洞中点双侧楼板跨洞组件未通过求解前类型化审计。");

        assemblies[0].SourceStraightPlateCount = 0;
        connections.RemoveAt(2);
        connections[1].InsideWallOpening = true;
        walls[1].BaseLateralConnectionCount = 0;
        StructuralConnectionAuditResult failed = StructuralConnectionAudit.Validate(walls, assemblies, connections);
        Require(!failed.Passed && HasConnectionIssue(failed, "G0C_THROUGH_ASSEMBLY_PART_MISSING")
            && HasConnectionIssue(failed, "G0C_CONNECTION_INSIDE_OPENING")
            && HasConnectionIssue(failed, "G0C_WALL_BASE_LATERAL_CONNECTION_MISSING"),
            "缺外侧钢板、洞口内连接或墙脚漏连接没有被墙肢级硬门识别。");
    }

    private static bool HasConnectionIssue(StructuralConnectionAuditResult result, string code)
    {
        foreach (StructuralConnectionAuditIssue issue in result.Issues) if (issue.Code == code) return true;
        return false;
    }

    private static void TestStructuralModelGate()
    {
        string fp1 = StructuralModelGate.ComputeContentFingerprint("wall", "parent-a", "segment-a",
            new[] { "thickness=200", "p0=0,0,0", "p1=3000,0,0" });
        string fp2 = StructuralModelGate.ComputeContentFingerprint("slab", "parent-b", "segment-b",
            new[] { "thickness=130", "p0=0,0,3000" });
        string scheme1 = StructuralModelGate.ComputeSchemeId(new[] { fp1, fp2 }, "graph", "rule", "model");
        string scheme2 = StructuralModelGate.ComputeSchemeId(new[] { fp2, fp1 }, "graph", "rule", "model");
        Require(scheme1 == scheme2, "scheme_id 未保持顺序无关的确定性。");

        var validTraces = new[]
        {
            new StructuralTraceInput { ElementUid = "w1", ElementType = "wall", SchemeId = scheme1, ParentUid = "parent-a", SegmentId = "segment-a", PersistedFingerprint = fp1, RecomputedFingerprint = fp1 },
            new StructuralTraceInput { ElementUid = "s1", ElementType = "slab", SchemeId = scheme1, ParentUid = "parent-b", SegmentId = "segment-b", PersistedFingerprint = fp2, RecomputedFingerprint = fp2 }
        };
        var validSections = new[]
        {
            new StructuralSectionInput { SectionId = "wall:w1", ElementUid = "w1", TotalThickness = 200, LayerThicknesses = new[] { 15.0, 0.4, 0.5, 168.2, 0.5, 0.4, 15.0 } },
            new StructuralSectionInput { SectionId = "slab:s1", ElementUid = "s1", TotalThickness = 130, LayerThicknesses = new[] { 13.0, 0.4, 0.4, 102.4, 0.4, 0.4, 13.0 } }
        };
        Require(StructuralModelGate.Validate(validTraces, validSections).Passed, "合法 G0 模型未通过。");

        var partial = new[] { new StructuralTraceInput { ElementUid = "w1", ElementType = "wall", ParentUid = "parent-a", RecomputedFingerprint = fp1 } };
        Require(HasIssue(StructuralModelGate.Validate(partial, validSections), "G0_TRACE_INCOMPLETE"), "追踪字段缺失未被拒绝。");

        var changed = new[] { new StructuralTraceInput { ElementUid = "w1", ElementType = "wall", SchemeId = scheme1, ParentUid = "parent-a", SegmentId = "segment-a", PersistedFingerprint = fp1, RecomputedFingerprint = fp2 } };
        Require(HasIssue(StructuralModelGate.Validate(changed, validSections), "G0_FINGERPRINT_MISMATCH"), "内容变更未触发指纹不匹配。");

        var duplicate = new[]
        {
            new StructuralTraceInput { ElementUid = "w1", ElementType = "wall", SchemeId = scheme1, ParentUid = "p", SegmentId = "same", PersistedFingerprint = fp1, RecomputedFingerprint = fp1 },
            new StructuralTraceInput { ElementUid = "w2", ElementType = "wall", SchemeId = scheme1, ParentUid = "p", SegmentId = "same", PersistedFingerprint = fp1, RecomputedFingerprint = fp1 }
        };
        Require(HasIssue(StructuralModelGate.Validate(duplicate, validSections), "G0_SEGMENT_DUPLICATE"), "重复 segment_id 未被拒绝。");

        var mixedTraceMode = new[]
        {
            validTraces[0],
            new StructuralTraceInput { ElementUid = "native-slab", ElementType = "slab", RecomputedFingerprint = fp2 }
        };
        Require(HasIssue(StructuralModelGate.Validate(mixedTraceMode, validSections), "G0_TRACE_MODE_MIXED"), "划分构件与原生构件混用未被拒绝。");

        var badLayers = new[] { new StructuralSectionInput { SectionId = "bad", ElementUid = "w1", TotalThickness = 200, LayerThicknesses = new[] { 15.0, 0.5, 170.0, 0.5, 15.0 } } };
        Require(HasIssue(StructuralModelGate.Validate(validTraces, badLayers), "G0_SECTION_THICKNESS_MISMATCH"), "分层厚度不守恒未被拒绝。");

        var negativeCore = new[] { new StructuralSectionInput { SectionId = "bad-core", ElementUid = "w1", TotalThickness = 20, LayerThicknesses = new[] { 10.0, 1.0, -2.0, 1.0, 10.0 } } };
        Require(HasIssue(StructuralModelGate.Validate(validTraces, negativeCore), "G0_SECTION_LAYER_INVALID"), "非正核心层未被拒绝。");
    }

    private static bool HasIssue(StructuralModelGateResult result, string code)
    {
        foreach (StructuralModelGateIssue issue in result.Issues) if (issue.Code == code) return true;
        return false;
    }

    private static void TestZeroResponseIsValid(string repositoryRoot, string openSeesPath, string artifactRoot)
    {
        string script = Path.Combine(repositoryRoot, "tests", "Axisnetextr.RunGateTests", "fixtures", "run_gate_zero_response.tcl");
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        int exitCode = RunOpenSees(openSeesPath, script, runDirectory);
        var validation = OpenSeesRunGate.Validate(runDirectory, exitCode, 2, 1, 0, 10, 0);

        Require(validation.Passed, "合法零响应被错误拒绝: " + validation.IssueCode + " " + validation.ErrorInfo);
    }

    private static void TestProductionModalStatusBlock(string repositoryRoot, string openSeesPath, string artifactRoot)
    {
        string script = Path.Combine(repositoryRoot, "tests", "Axisnetextr.RunGateTests", "fixtures", "run_gate_modal_success.tcl");
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        int exitCode = RunOpenSees(openSeesPath, script, runDirectory);
        string statusPath = Path.Combine(runDirectory, OpenSeesRunGate.StatusFileName);
        string status = File.Exists(statusPath) ? File.ReadAllText(statusPath, Encoding.UTF8) : "";
        string log = File.ReadAllText(Path.Combine(runDirectory, "opensees_log.txt"), Encoding.UTF8);
        var validation = OpenSeesRunGate.Validate(runDirectory, exitCode, 8, 1, 0, 10, 6);

        Require(exitCode == 0, "生产模态状态块非零退出: " + exitCode + Environment.NewLine + log);
        Require(validation.Passed, "生产模态状态块未通过完整 G1 契约: " + validation.IssueCode + " " + validation.ErrorInfo);
        Require(validation.Outputs.Count == 8, "生产模态状态块未校验全部 8 个必要输出。");
        Require(status.Contains("status=passed"), "生产模态状态块没有到达 passed。" + Environment.NewLine + status);
        Require(status.Contains("analyze_return_code=0"), "生产模态状态块没有记录 analyze=0。");
        Require(log.Contains("Mode 6:"), "生产模态状态块没有输出完整 6 阶周期。");
        for (int mode = 1; mode <= 6; mode++)
        {
            string modePath = Path.Combine(runDirectory, "eigen_mode" + mode + ".txt");
            Require(File.Exists(modePath) && new FileInfo(modePath).Length > 0,
                "模态 recorder 为空: " + modePath);
        }
    }

    private static void TestUniqueRunDirectories(string artifactRoot)
    {
        string first = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        string second = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        Require(!string.Equals(first, second, StringComparison.OrdinalIgnoreCase), "运行目录不唯一。");
        Require(Directory.Exists(first) && Directory.Exists(second), "运行目录没有创建成功。");
    }

    private static void TestSuccessfulRun(string repositoryRoot, string openSeesPath, string artifactRoot)
    {
        string script = Path.Combine(repositoryRoot, "tests", "Axisnetextr.RunGateTests", "fixtures", "run_gate_success.tcl");
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        DateTime started = DateTime.UtcNow;
        int exitCode = RunOpenSees(openSeesPath, script, runDirectory);
        var validation = OpenSeesRunGate.Validate(runDirectory, exitCode, 2, 1, 0, 10, 0);

        Require(validation.Passed, "正向算例未通过: " + validation.IssueCode + " " + validation.ErrorInfo);
        Require(validation.AnalyzeReturnCode == 0, "正向算例 analyze 返回码不是 0。");
        Require(validation.Outputs.Count == 2, "正向算例没有校验两个必要 recorder。");

        string manifest = OpenSeesRunGate.WriteManifest(
            runDirectory, openSeesPath, script, started, DateTime.UtcNow, validation);
        Require(File.Exists(manifest), "没有生成 manifest。");
        using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest, Encoding.UTF8)))
        {
            Require(document.RootElement.GetProperty("gate_status").GetString() == "passed", "manifest gate_status 错误。");
            Require(document.RootElement.GetProperty("analyze_return_code").GetInt32() == 0, "manifest analyze 返回码错误。");
        }
    }

    private static void TestFailedRun(string repositoryRoot, string openSeesPath, string artifactRoot)
    {
        string script = Path.Combine(repositoryRoot, "tests", "Axisnetextr.RunGateTests", "fixtures", "run_gate_failure.tcl");
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        int exitCode = RunOpenSees(openSeesPath, script, runDirectory);
        var validation = OpenSeesRunGate.Validate(runDirectory, exitCode, 2, 1, 0, 10, 0);

        Require(!validation.Passed, "奇异体系被错误判定为成功。");
        Require(validation.AnalyzeReturnCode != 0, "奇异体系 analyze 返回码没有被读取。");
        Require(validation.IssueCode == "G1_ANALYSIS_FAILED", "静力失败 issue code 不正确: " + validation.IssueCode);
    }

    private static void TestMalformedNumericOutput(string repositoryRoot, string openSeesPath, string artifactRoot)
    {
        string script = Path.Combine(repositoryRoot, "tests", "Axisnetextr.RunGateTests", "fixtures", "run_gate_success.tcl");
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        int exitCode = RunOpenSees(openSeesPath, script, runDirectory);
        string displacement = Path.Combine(runDirectory, "displacement.txt");
        string[] lines = File.ReadAllLines(displacement, Encoding.UTF8);
        string[] tokens = lines[0].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        tokens[0] = "not-a-number";
        lines[0] = string.Join(" ", tokens);
        File.WriteAllLines(displacement, lines, new UTF8Encoding(false));

        var validation = OpenSeesRunGate.Validate(runDirectory, exitCode, 2, 1, 0, 10, 0);
        Require(!validation.Passed, "非数值输出被错误判定为成功。");
        Require(validation.IssueCode == "G1_OUTPUT_NON_NUMERIC", "非数值 issue code 不正确: " + validation.IssueCode);
    }

    private static void TestEmptyOutput(string repositoryRoot, string openSeesPath, string artifactRoot)
    {
        string script = Path.Combine(repositoryRoot, "tests", "Axisnetextr.RunGateTests", "fixtures", "run_gate_success.tcl");
        string runDirectory = OpenSeesRunGate.CreateRunDirectory(artifactRoot);
        int exitCode = RunOpenSees(openSeesPath, script, runDirectory);
        File.WriteAllText(Path.Combine(runDirectory, "baseReaction.txt"), "", new UTF8Encoding(false));

        var validation = OpenSeesRunGate.Validate(runDirectory, exitCode, 2, 1, 0, 10, 0);
        Require(!validation.Passed, "空结果文件被错误判定为成功。");
        Require(validation.IssueCode == "G1_OUTPUT_EMPTY", "空文件 issue code 不正确: " + validation.IssueCode);
    }

    private static int RunOpenSees(string executable, string script, string runDirectory)
    {
        var log = new StringBuilder();
        object logLock = new object();
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = "\"" + script + "\"",
            WorkingDirectory = runDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using (var process = new Process { StartInfo = psi })
        {
            process.OutputDataReceived += (sender, eventArgs) =>
            {
                if (eventArgs.Data != null) lock (logLock) log.AppendLine(eventArgs.Data);
            };
            process.ErrorDataReceived += (sender, eventArgs) =>
            {
                if (eventArgs.Data != null) lock (logLock) log.AppendLine(eventArgs.Data);
            };
            Require(process.Start(), "无法启动 OpenSees。");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit(30000))
            {
                process.Kill(true);
                process.WaitForExit();
                throw new TimeoutException("OpenSees 测试超时。");
            }
            process.WaitForExit();
            File.WriteAllText(Path.Combine(runDirectory, "opensees_log.txt"), log.ToString(), new UTF8Encoding(false));
            return process.ExitCode;
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Axisnetextr.csproj"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("无法定位 Axisnetextr 项目根目录，请把项目路径作为第一个参数传入。");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
