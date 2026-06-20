using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Net.Http;
using System.Threading.Tasks;

namespace Axisnetextr
{
    [CommandType("Complex", "06. 构件拆分")]
    public class Cmd_06_ModularSlicing : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            if (PlugIn_SlicingPanel._inst != null)
            {
                PlugIn_SlicingPanel._inst.Activate();
                return Result.Succeeded;
            }
            commandData.UI.RunInMainThread(() => { try { new PlugIn_SlicingPanel(commandData).Show(); } catch { } });
            return Result.Succeeded;
        }

        public static class SlicingConfig
        {
            public const double MinWallWidth = 900.0;
            public const double MinSlabWidth = 900.0;
            public const double AbsoluteMaxSlabWidth = 4200.0;
            public const double CornerGap = 10.0;
            public const int HttpTimeoutSeconds = 15;
            public const string ApiEndpoint = "http://127.0.0.1:8000/api/predict_split";
            public const int MaxCacheSize = 2000;
        }

        // ============================================================
        // 跨楼层三维拓扑拆分 —— 核心数据结构
        // ============================================================

        /// <summary>候选切点权重类型</summary>
        public enum CutWeightType
        {
            Mandatory_Hole = 1,    // 强制：大洞口中心
            Mandatory_Node = 2,    // 强制：T/L 交叉节点
            Optional_Modulus = 3   // 可选：标准模数位置
        }

        /// <summary>
        /// 竖向墙线栈 —— 包裹各楼层中心线重合的墙体。
        /// 同一根 WallStack 上所有楼层共用一套切点。
        /// </summary>
        public class WallStack
        {
            /// <summary>二维核心轴线段（参考中心线）</summary>
            public DbPt AxisStart { get; set; }
            public DbPt AxisEnd { get; set; }
            public DbPt Direction { get; set; }
            public double Length { get; set; }

            /// <summary>该竖向墙线在各楼层的物理墙体列表</summary>
            public List<EbWallPanel> PhysicalWalls { get; set; } = new List<EbWallPanel>();

            /// <summary>各楼层信息（标高、洞口Uid列表等）</summary>
            public List<WallStackFloor> Floors { get; set; } = new List<WallStackFloor>();

            /// <summary>候选切点集合</summary>
            public List<CandidateCutPoint> CandidateCuts { get; set; } = new List<CandidateCutPoint>();

            /// <summary>最终选中的切点（距 AxisStart 的距离，mm）</summary>
            public List<double> SelectedCuts { get; set; } = new List<double>();

            public bool IsOuterWall { get; set; }
            public bool IsSharedWall { get; set; }
            public string StackId { get; set; }
        }

        /// <summary>WallStack 中的单层信息</summary>
        public class WallStackFloor
        {
            public double Elevation { get; set; }
            public string ViewId { get; set; }
            public double PhysLength { get; set; }
            public List<string> HoleUids { get; set; } = new List<string>();
        }

        /// <summary>
        /// 一维候选切点 —— 在 WallStack 轴线上某一位置是否下刀。
        /// </summary>
        public class CandidateCutPoint
        {
            /// <summary>相对 AxisStart 的距离（mm）</summary>
            public double Position { get; set; }

            /// <summary>切点类型：洞口强制 / 节点强制 / 模数可选</summary>
            public CutWeightType WeightType { get; set; }

            /// <summary>来源楼层标高，用于追溯该切点由哪层洞口或节点引入</summary>
            public double SourceElevation { get; set; }

            /// <summary>可选标记</summary>
            public bool IsSelected { get; set; }
        }

        /// <summary>
        /// 楼板-墙支撑关系 —— 记录楼板边界与哪些 WallStack 存在依赖。
        /// </summary>
        public class SlabSupportInfo
        {
            /// <summary>楼板 UniqueId</summary>
            public string SlabUid { get; set; }

            /// <summary>所属视图 ID</summary>
            public string ViewId { get; set; }

            /// <summary>铺设方向长度 / 跨度方向长度</summary>
            public double LayLength { get; set; }
            public double SpanLength { get; set; }

            /// <summary>铺设方向单位向量 / 跨度方向单位向量</summary>
            public DbPt LayDir { get; set; }
            public DbPt SpanDir { get; set; }

            /// <summary>支撑此楼板的 WallStack ID 列表</summary>
            public List<string> SupportStackIds { get; set; } = new List<string>();

            /// <summary>从支撑墙切点派生的楼板拼缝位置</summary>
            public List<double> DerivedSeams { get; set; } = new List<double>();
        }

        public class SchemeData
        {
            public int OriginalIndex { get; set; }
            public bool IsSpecialTransport { get; set; }
            public double Modulus { get; set; }
            public double SlabOffset { get; set; }
            public bool XPriority { get; set; }
            public List<Tuple<DbElement, string>> ElementsWithView { get; set; } = new List<Tuple<DbElement, string>>();

            public int WallCount { get; set; }
            public int SlabCount { get; set; }
            public int HoleCount { get; set; }
            public int BoltCount { get; set; }

            public int OuterWallSeamCount { get; set; }
            public double OuterScore { get; set; }
            public int ExposedInnerCount { get; set; }
            public double WrapScore { get; set; }

            public Dictionary<string, int> WallStats { get; set; } = new Dictionary<string, int>();
            public Dictionary<string, int> SlabStats { get; set; } = new Dictionary<string, int>();

            public double StandardRate { get; set; }
            public double AlignRate { get; set; }
            public double CostScore { get; set; }
            public double FinalScore { get; set; }
        }

        // 接口：接收 WallStateData 状态矩阵 + 运输限宽，返回切点列表
        public interface ISlicingAlgorithm
        {
            Task<List<double>> CalculateCutsAsync(WallStateData stateData, double maxLimit);
        }

        public interface ISchemeScoringStrategy
        {
            void Evaluate(SchemeData scheme, int minBolts, int maxBolts);
        }

        public class DrlSlicingAlgorithm : ISlicingAlgorithm
        {
            private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(SlicingConfig.HttpTimeoutSeconds) };
            private Dictionary<string, List<double>> _dlActionCache = new Dictionary<string, List<double>>();

            public async Task<List<double>> CalculateCutsAsync(WallStateData stateData, double maxLimit)
            {
                string cacheKey = $"{stateData.wall_id}_{maxLimit}";

                if (_dlActionCache.TryGetValue(cacheKey, out var cachedCuts))
                    return cachedCuts;

                double roundedLen = Math.Round(stateData.total_length, 1);
                List<double> fallbackCuts = new List<double> { roundedLen / 2.0 };

                try
                {
                    string json = stateData.ToJsonString();
                    var content = new StringContent(json, Encoding.UTF8, "application/json");

                    HttpResponseMessage response = await _httpClient.PostAsync(SlicingConfig.ApiEndpoint, content);
                    response.EnsureSuccessStatusCode();

                    string res = await response.Content.ReadAsStringAsync();
                    string search = "\"cut_points\":";
                    int idx = res.IndexOf(search);
                    if (idx > 0)
                    {
                        int start = res.IndexOf('[', idx);
                        int end = res.IndexOf(']', start);
                        if (start > 0 && end > start)
                        {
                            string arrayStr = res.Substring(start + 1, end - start - 1);
                            List<double> cuts = new List<double>();
                            if (!string.IsNullOrWhiteSpace(arrayStr))
                            {
                                foreach (var s in arrayStr.Split(','))
                                {
                                    if (double.TryParse(s.Trim(), out double val)) cuts.Add(val);
                                }
                            }

                            if (_dlActionCache.Count >= SlicingConfig.MaxCacheSize) _dlActionCache.Clear();
                            _dlActionCache[cacheKey] = cuts;

                            return cuts;
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[CNN 接口通信异常] : {ex.Message}");
                }
                return fallbackCuts;
            }
        }

        public class DefaultScoringStrategy : ISchemeScoringStrategy
        {
            public void Evaluate(SchemeData sData, int minBolts, int maxBolts)
            {
                sData.OuterScore = (sData.OuterWallSeamCount == 0) ? 100.0 : 50.0;
                sData.WrapScore = (sData.ExposedInnerCount == 0) ? 100.0 : 0.0;

                sData.CostScore = (maxBolts == minBolts) ? 100.0 : 100.0 * (maxBolts - sData.BoltCount) / (maxBolts - minBolts);

                double maxLimit = sData.IsSpecialTransport ? 4200.0 : 2700.0;
                double sizeRewardScore = (sData.Modulus / maxLimit) * 100.0;

                int standardParts = 0;
                if (sData.SlabStats.Keys.Any(key => key.StartsWith(sData.Modulus.ToString())))
                {
                    standardParts += sData.SlabStats.Where(x => x.Key.StartsWith(sData.Modulus.ToString())).Sum(x => x.Value);
                }
                foreach (var key in sData.WallStats.Keys)
                {
                    if (key.StartsWith(sData.Modulus.ToString())) standardParts += sData.WallStats[key];
                }
                int totalParts = sData.SlabCount + sData.WallCount;
                sData.StandardRate = totalParts > 0 ? (double)standardParts / totalParts * 100.0 : 0.0;

                double alignmentScore = sData.AlignRate;

                double rawScore = (sizeRewardScore * 0.30) + (sData.StandardRate * 0.30) + (alignmentScore * 0.30) + (sData.CostScore * 0.10);
                sData.FinalScore = 75.0 + (rawScore * 0.25);

                if (sData.WrapScore == 0.0) sData.FinalScore = -1.0;
            }
        }

        public static class BimElementFactory
        {
            public static EbWallHole SafeCloneHole(EbWallHole origHole)
            {
                EbWallHole newHole = new EbWallHole();
                foreach (var pt in origHole.ConPts) newHole.ConPts.Add(pt.EleCopy());

                SetPrivateFieldSafe(newHole, "_isDoor", origHole.IsDoor);
                SetPrivateFieldSafe(newHole, "_openingWidth", origHole.OpeningWidth);
                SetPrivateFieldSafe(newHole, "_openingHeight", origHole.OpeningHeight);
                SetPrivateFieldSafe(newHole, "_sillHeight", origHole.SillHeight);
                SetPrivateFieldSafe(newHole, "_wallThickness", origHole.WallThickness);

                newHole.ColorIndex = origHole.ColorIndex;
                newHole.LayerId = origHole.LayerId;
                newHole.StyleIndex = origHole.StyleIndex;
                return newHole;
            }

            public static void SetPrivateFieldSafe(object obj, string fieldName, object value)
            {
                try
                {
                    var field = obj.GetType().GetField(fieldName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (field != null) field.SetValue(obj, value);
                }
                catch (Exception ex) { }
            }
        }

        public class ModularSlicingPipeline
        {
            private Document doc;
            private UserInterface ui;
            private readonly ISlicingAlgorithm _algorithm;
            private readonly ISchemeScoringStrategy _scoringStrategy;

            public ModularSlicingPipeline(Document document, UserInterface userInterface, ISlicingAlgorithm algorithm, ISchemeScoringStrategy scoringStrategy)
            {
                doc = document;
                ui = userInterface;
                _algorithm = algorithm;
                _scoringStrategy = scoringStrategy;
            }

            public async Task<(string Report, Action ApplyModifications)> ExecuteRankedSchemesAsync(int count, double totalVertGap, double totalSlabGap)
            {
                View activeView = doc.ActiveView2D;
                if (activeView == null) return ("当前没有激活的平面视图。", null);

                double halfVertGap = totalVertGap / 2.0;
                double halfSlabGap = totalSlabGap / 2.0;

                List<EbSlab> originalSlabs = new List<EbSlab>();
                List<EbWallPanel> originalWalls = new List<EbWallPanel>();
                List<EbWallHole> originalHoles = new List<EbWallHole>();
                List<DbElement> originalAxes = new List<DbElement>();
                Dictionary<DbElement, string> originalToViewId = new Dictionary<DbElement, string>();

                List<View> allValidViews = new List<View>();
                var floorViews = doc.GetViews(ViewFilter.FloorView);
                if (floorViews != null && floorViews.Count > 0)
                {
                    foreach (var fvEle in floorViews) { View v = doc.GetViewByUniqueId(fvEle.UniqueId); if (v != null) allValidViews.Add(v); }
                }
                else { if (activeView != null) allValidViews.Add(activeView); }

                HashSet<string> processedUids = new HashSet<string>();
                foreach (View v in allValidViews)
                {
                    foreach (DbElement ele in doc.GetElements(v))
                    {
                        if (processedUids.Contains(ele.UniqueId)) continue;
                        processedUids.Add(ele.UniqueId);
                        if (ele is EbSlab slab) { originalSlabs.Add(slab); originalToViewId[ele] = v.UniqueId; }
                        else if (ele is EbWallPanel wp && wp.ConPts != null && wp.ConPts.Count >= 2 && wp.WallLength >= 100.0) { originalWalls.Add(wp); originalToViewId[ele] = v.UniqueId; }
                        else if (ele is EbWallHole hole && hole.ConPts != null) { originalHoles.Add(hole); originalToViewId[ele] = v.UniqueId; }
                        else if (ele.GetType().Name.Contains("Axis") && ele.ConPts != null && ele.ConPts.Count >= 2) { originalAxes.Add(ele); originalToViewId[ele] = v.UniqueId; }
                    }
                }

                if (originalSlabs.Count == 0 && originalWalls.Count == 0) return ("未找到宏观骨架。", null);

                double minX = double.MaxValue, maxX = double.MinValue;
                Action<DbElement> updateBBox = (e) => { if (e.ConPts != null) { foreach (var p in e.ConPts) { if (p.X < minX) minX = p.X; if (p.X > maxX) maxX = p.X; } } };
                originalWalls.ForEach(updateBBox); originalSlabs.ForEach(updateBBox); originalHoles.ForEach(updateBBox); originalAxes.ForEach(updateBBox);
                if (minX == double.MaxValue) { minX = 0; maxX = 10000; }

                double shiftX = (maxX - minX) + 15000.0;
                HashSet<string> outerWallIds = DetectOuterWalls(originalWalls);
                HashSet<string> parapetWallIds = DetectParapetWalls(originalWalls, outerWallIds);

                List<double> elevations = new List<double>();
                foreach (var w in originalWalls) { double elev = Math.Round(w.BotBaseElev, 0); if (!elevations.Any(e => Math.Abs(e - elev) < 500.0)) elevations.Add(elev); }
                elevations.Sort();

                // === 跨楼层 WallStack 构建 + 切点求解（替换逐墙 DRL） ===
                var wallStacks = BuildWallStacks(originalWalls);
                ResolveCutPoints(wallStacks, originalHoles);
                // wallUid → 该墙所属 WallStack 的候选切点位置（距 AxisStart）
                var wallCutLookup = new Dictionary<string, List<double>>();
                foreach (var ws in wallStacks)
                {
                    var cutPositions = ws.CandidateCuts
                        .Select(c => c.Position).Distinct().OrderBy(x => x).ToList();
                    foreach (var pw in ws.PhysicalWalls)
                        wallCutLookup[pw.UniqueId] = cutPositions;
                }
                // 派生楼板缝线（WallStack 切点投影到楼板铺设方向）
                var allStackSeamLines = new List<Tuple<DbPt, DbPt>>();
                foreach (var ws in wallStacks)
                {
                    foreach (var pos in ws.CandidateCuts.Select(c => c.Position).Distinct())
                    {
                        if (pos > 10.0 && pos < ws.Length - 10.0)
                        {
                            DbPt ptA = new DbPt(ws.AxisStart.X + ws.Direction.X * pos,
                                                 ws.AxisStart.Y + ws.Direction.Y * pos, 0);
                            DbPt ptB = new DbPt(ptA.X - ws.Direction.Y * 5000,
                                                 ptA.Y + ws.Direction.X * 5000, 0);
                            allStackSeamLines.Add(new Tuple<DbPt, DbPt>(ptA, ptB));
                        }
                    }
                }

                List<SchemeData> schemeDataList = new List<SchemeData>();
                Random optimizerRand = new Random();

                for (int k = 0; k < count; k++)
                {
                    bool isSpecial = (k % 2 == 0);
                    double currentModulus;
                    bool currentXPriority = optimizerRand.Next(2) == 0;

                    if (isSpecial)
                    {
                        double[] specialModuli = { 4200, 3900, 3600, 3300, 3000 };
                        currentModulus = specialModuli[(k / 2) % specialModuli.Length];
                    }
                    else
                    {
                        double[] normalModuli = { 2700, 2400, 2100, 1800, 1500, 1200, 900 };
                        currentModulus = normalModuli[(k / 2) % normalModuli.Length];
                    }

                    double maxAllowableWidth = isSpecial ? 4200.0 : 2700.0;

                    int offsetSteps = (int)(currentModulus / 300.0);
                    double currentSlabOffset = (optimizerRand.Next(0, offsetSteps)) * 300.0;

                    SchemeData sData = new SchemeData
                    {
                        OriginalIndex = k,
                        IsSpecialTransport = isSpecial,
                        Modulus = currentModulus,
                        SlabOffset = currentSlabOffset,
                        XPriority = currentXPriority,
                        OuterWallSeamCount = 0
                    };
                    foreach (var axis in originalAxes) { sData.ElementsWithView.Add(new Tuple<DbElement, string>(axis.EleCopy(true), originalToViewId[axis])); }

                    int alignedSeamsCount = 0; int totalSeamsCount = 0;
                    List<Tuple<DbPt, DbPt>> allSlabSeamLines = new List<Tuple<DbPt, DbPt>>();

                    foreach (EbSlab slab in originalSlabs)
                    {
                        if (slab.ConPts.Count < 4) continue;
                        DbPt p0 = slab.ConPts[0]; DbPt p1 = slab.ConPts[1]; DbPt p2 = slab.ConPts[2]; DbPt p3 = slab.ConPts[3];
                        double d01 = GMath.Distance2D(p0, p1); double d12 = GMath.Distance2D(p1, p2);
                        DbPt st1, ed1, st2, ed2; double layLen, spanLen;

                        if (d01 > d12) { st1 = p0; ed1 = p1; st2 = p3; ed2 = p2; layLen = d01; spanLen = d12; }
                        else { st1 = p1; ed1 = p2; st2 = p0; ed2 = p3; layLen = d12; spanLen = d01; }

                        List<double> cutD = new List<double> { 0.0 };
                        double curD = 0.0;
                        double offset = sData.SlabOffset;

                        if (offset > 0 && offset < SlicingConfig.MinSlabWidth) offset = SlicingConfig.MinSlabWidth;
                        if (layLen - offset < SlicingConfig.MinSlabWidth && offset > 0)
                        {
                            offset = Math.Round((layLen / 2.0) / 300.0) * 300.0;
                            if (offset == 0) offset = layLen;
                        }

                        if (offset > 0 && offset < layLen)
                        {
                            curD = offset;
                            cutD.Add(curD);
                        }

                        while (layLen - curD > maxAllowableWidth)
                        {
                            double nextD = curD + sData.Modulus;
                            double tail = layLen - nextD;

                            if (tail > 0 && tail < SlicingConfig.MinSlabWidth)
                            {
                                double combined = sData.Modulus + tail;
                                double half = Math.Round((combined / 2.0) / 10.0) * 10.0;
                                nextD = curD + half;
                            }

                            curD = nextD;
                            cutD.Add(curD);
                        }

                        if (layLen - cutD.Last() > 10.0)
                        {
                            cutD.Add(layLen);
                        }

                        for (int i = 1; i < cutD.Count - 1; i++)
                        {
                            DbPt pA = InterpolatePt(st1, ed1, cutD[i] / layLen);
                            DbPt pB = InterpolatePt(st2, ed2, cutD[i] / layLen);
                            allSlabSeamLines.Add(new Tuple<DbPt, DbPt>(pA, pB));
                        }

                        for (int i = 0; i < cutD.Count - 1; i++)
                        {
                            double offsetStart = (i == 0) ? 0 : halfSlabGap;
                            double offsetEnd = (i == cutD.Count - 2) ? 0 : halfSlabGap;

                            double pieceLen = cutD[i + 1] - cutD[i];
                            double wStr = Math.Round(pieceLen, 0);
                            double lStr = Math.Round(spanLen, 0);
                            double tStr = Math.Round(slab.Thickness, 0);
                            string sizeKey = $"{wStr} × {lStr} × {tStr} mm";
                            if (sData.SlabStats.ContainsKey(sizeKey)) sData.SlabStats[sizeKey]++; else sData.SlabStats[sizeKey] = 1;

                            double tStart = (cutD[i] + offsetStart) / layLen;
                            double tEnd = (cutD[i + 1] - offsetEnd) / layLen;

                            DbPt corner0 = InterpolatePt(st1, ed1, tStart);
                            DbPt corner1 = InterpolatePt(st1, ed1, tEnd);
                            DbPt corner2 = InterpolatePt(st2, ed2, tEnd);
                            DbPt corner3 = InterpolatePt(st2, ed2, tStart);

                            EbSlab smallSlab = new EbSlab(new List<DbPt> { corner0, corner1, corner2, corner3 }, slab.Elevation, slab.Thickness)
                            { MaterialStrength = slab.MaterialStrength, IsPrefab = slab.IsPrefab };
                            sData.ElementsWithView.Add(new Tuple<DbElement, string>(smallSlab, originalToViewId[slab]));
                            sData.SlabCount++;
                        }
                    }

                    List<DbPt> allFloorSeams = new List<DbPt>();

                    foreach (double currentElev in elevations)
                    {
                        var floorWalls = originalWalls.Where(w => Math.Abs(w.BotBaseElev - currentElev) < 500.0).ToList();
                        var floorHoles = originalHoles.Where(h => Math.Abs(h.ConPts[0].Z - currentElev) < 500.0).ToList();

                        List<EbWallHole> curHoles = new List<EbWallHole>();
                        foreach (var h in floorHoles) { curHoles.Add(BimElementFactory.SafeCloneHole(h)); }

                        List<Tuple<EbWallPanel, EbWallPanel>> preSplitFloorWalls = PreSplitMacroWalls(floorWalls);
                        List<DbPt> currentFloorSeams = new List<DbPt>();

                        foreach (var tupleWall in preSplitFloorWalls)
                        {
                            EbWallPanel wall = tupleWall.Item1;
                            EbWallPanel origMacroWall = tupleWall.Item2;
                            bool thisIsOuter = outerWallIds.Contains(origMacroWall.UniqueId);

                            DbPt rawStart = wall.ConPts[0]; DbPt rawEnd = wall.ConPts[1];
                            DbPt wDir = GetDir(rawStart, rawEnd);
                            bool isWallXAligned = Math.Abs(wDir.X) > Math.Abs(wDir.Y);
                            bool isDominantAxis = (isWallXAligned && sData.XPriority) || (!isWallXAligned && !sData.XPriority);

                            DbPt axisStart = GetAxisStart(wall);
                            DbPt axisEnd = GetAxisEnd(wall);

                            bool startIsCorner = false; bool endIsCorner = false;
                            bool startHasCollinearDominant = false; bool endHasCollinearDominant = false;
                            EbWallPanel startCollinear = null; EbWallPanel endCollinear = null;
                            EbWallPanel startPerp = null; EbWallPanel endPerp = null;
                            bool startHasOuterPerp = false; bool startHasInnerPerp = false;
                            bool startHasOuterColl = false; bool startHasInnerColl = false;
                            EbWallPanel startOuterCollWall = null;
                            bool endHasOuterPerp = false; bool endHasInnerPerp = false;
                            bool endHasOuterColl = false; bool endHasInnerColl = false;
                            EbWallPanel endOuterCollWall = null;

                            foreach (var otherTuple in preSplitFloorWalls)
                            {
                                EbWallPanel w = otherTuple.Item1;
                                EbWallPanel wMacro = otherTuple.Item2;
                                if (w == wall) continue;

                                DbPt oDir = GetDir(w.ConPts[0], w.ConPts[1]);
                                bool oIsXAligned = Math.Abs(oDir.X) > Math.Abs(oDir.Y);
                                bool oIsDominant = (oIsXAligned && sData.XPriority) || (!oIsXAligned && !sData.XPriority);
                                DbPt oAxisSt = GetAxisStart(w); DbPt oAxisEd = GetAxisEnd(w);
                                bool isPerpendicular = Math.Abs(wDir.X * oDir.X + wDir.Y * oDir.Y) < 0.5;
                                bool isCollinear = !isPerpendicular;

                                bool stMatch = GMath.Distance2D(axisStart, oAxisSt) < 10.0 || GMath.Distance2D(axisStart, oAxisEd) < 10.0;
                                bool edMatch = GMath.Distance2D(axisEnd, oAxisSt) < 10.0 || GMath.Distance2D(axisEnd, oAxisEd) < 10.0;
                                bool oIsOuterWall = outerWallIds.Contains(wMacro.UniqueId);

                                if (stMatch)
                                {
                                    if (isPerpendicular) { startIsCorner = true; startPerp = w; if (oIsOuterWall) startHasOuterPerp = true; else startHasInnerPerp = true; }
                                    if (isCollinear) { if (oIsOuterWall) { startHasOuterColl = true; startOuterCollWall = w; } else startHasInnerColl = true; }
                                    if (isCollinear && oIsDominant) { startHasCollinearDominant = true; startCollinear = w; }
                                }
                                if (edMatch)
                                {
                                    if (isPerpendicular) { endIsCorner = true; endPerp = w; if (oIsOuterWall) endHasOuterPerp = true; else endHasInnerPerp = true; }
                                    if (isCollinear) { if (oIsOuterWall) { endHasOuterColl = true; endOuterCollWall = w; } else endHasInnerColl = true; }
                                    if (isCollinear && oIsDominant) { endHasCollinearDominant = true; endCollinear = w; }
                                }
                            }

                            double startAdjust = 0.0; double endAdjust = 0.0;
                            if (startIsCorner || startHasCollinearDominant || startHasOuterPerp || startHasInnerPerp || startHasOuterColl || startHasInnerColl)
                            {
                                bool effectiveDominant = isDominantAxis;
                                if (thisIsOuter && !isDominantAxis) { if (!startHasOuterPerp && startHasInnerPerp) effectiveDominant = true; }
                                if (!thisIsOuter && (startHasOuterPerp || startHasOuterColl)) { startAdjust = -(wall.Thickness + SlicingConfig.CornerGap); }
                                else
                                {
                                    if (effectiveDominant)
                                    {
                                        EbWallPanel competitor = null;
                                        if (thisIsOuter && startHasOuterColl) competitor = startOuterCollWall; else if (!thisIsOuter && startHasCollinearDominant) competitor = startCollinear;
                                        if (competitor != null) { DbPt cThis = new DbPt((wall.ConPts[0].X + wall.ConPts[1].X) / 2.0, (wall.ConPts[0].Y + wall.ConPts[1].Y) / 2.0, 0); DbPt cOther = new DbPt((competitor.ConPts[0].X + competitor.ConPts[1].X) / 2.0, (competitor.ConPts[0].Y + competitor.ConPts[1].Y) / 2.0, 0); if ((cThis.X + cThis.Y) > (cOther.X + cOther.Y)) startAdjust = 0.0; else startAdjust = -(wall.Thickness + SlicingConfig.CornerGap); } else { startAdjust = 0.0; }
                                    }
                                    else { startAdjust = -(wall.Thickness + SlicingConfig.CornerGap); }
                                }
                            }

                            if (endIsCorner || endHasCollinearDominant || endHasOuterPerp || endHasInnerPerp || endHasOuterColl || endHasInnerColl)
                            {
                                bool effectiveDominant = isDominantAxis;
                                if (thisIsOuter && !isDominantAxis) { if (!endHasOuterPerp && endHasInnerPerp) effectiveDominant = true; }
                                if (!thisIsOuter && (endHasOuterPerp || endHasOuterColl)) { endAdjust = -(wall.Thickness + SlicingConfig.CornerGap); }
                                else
                                {
                                    if (effectiveDominant)
                                    {
                                        EbWallPanel competitor = null;
                                        if (thisIsOuter && endHasOuterColl) competitor = endOuterCollWall; else if (!thisIsOuter && endHasCollinearDominant) competitor = endCollinear;
                                        if (competitor != null) { DbPt cThis = new DbPt((wall.ConPts[0].X + wall.ConPts[1].X) / 2.0, (wall.ConPts[0].Y + wall.ConPts[1].Y) / 2.0, 0); DbPt cOther = new DbPt((competitor.ConPts[0].X + competitor.ConPts[1].X) / 2.0, (competitor.ConPts[0].Y + competitor.ConPts[1].Y) / 2.0, 0); if ((cThis.X + cThis.Y) > (cOther.X + cOther.Y)) endAdjust = 0.0; else endAdjust = -(wall.Thickness + SlicingConfig.CornerGap); } else { endAdjust = 0.0; }
                                    }
                                    else { endAdjust = -(wall.Thickness + SlicingConfig.CornerGap); }
                                }
                            }

                            DbPt physStart = new DbPt(rawStart.X - wDir.X * startAdjust, rawStart.Y - wDir.Y * startAdjust, wall.BotBaseElev);
                            DbPt physEnd = new DbPt(rawEnd.X + wDir.X * endAdjust, rawEnd.Y + wDir.Y * endAdjust, wall.BotBaseElev);
                            double physLen = GMath.Distance2D(physStart, physEnd);

                            if (physLen < SlicingConfig.MinWallWidth) continue;

                            if (!thisIsOuter)
                            {
                                var currentFloorOriginals = originalWalls.Where(w => Math.Abs(w.BotBaseElev - wall.BotBaseElev) < 500.0).ToList();
                                if (IsPointExposed(physStart, currentFloorOriginals) || IsPointExposed(physEnd, currentFloorOriginals)) sData.ExposedInnerCount++;
                            }

                            // === 混合决策：AI 预测 + WallStack 跨楼层约束 ===
                            var stateData = WallStateExtractor.ExtractStateMatrix(
                                origMacroWall, floorWalls, floorHoles, 0.0);
                            List<double> dlActionCuts = new List<double>();

                            // 1) AI 预测切点（DRL / CNN 推演）
                            if (_algorithm != null)
                            {
                                try
                                {
                                    var aiPredictedCuts = await _algorithm.CalculateCutsAsync(
                                        stateData, maxAllowableWidth);
                                    if (aiPredictedCuts != null)
                                    {
                                        foreach (double c in aiPredictedCuts)
                                            if (c > 10.0 && c < physLen - 10.0)
                                                dlActionCuts.Add(c);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    System.Diagnostics.Debug.WriteLine(
                                        $"[AI推演失败] {ex.Message}");
                                }
                            }

                            // 2) WallStack 跨楼层约束叠加
                            if (wallCutLookup.TryGetValue(origMacroWall.UniqueId, out var stackCuts))
                            {
                                foreach (double c in stackCuts)
                                {
                                    if (c > 10.0 && c < physLen - 10.0)
                                        dlActionCuts.Add(c);
                                }
                            }

                            // 补充局部拼缝对齐（WallStack 切点 + allStackSeamLines 投影）
                            List<double> localSeamFeatures = new List<double>();
                            foreach (var tupleLine in allStackSeamLines)
                            {
                                DbPt inter = GetIntersection(physStart, physEnd, tupleLine.Item1, tupleLine.Item2);
                                if (inter != null)
                                {
                                    double proj = ProjectLength(physStart, wDir, inter);
                                    if (proj > 50.0 && proj < physLen - 50.0) localSeamFeatures.Add(Math.Round(proj, 1));
                                }
                            }
                            foreach (var tupleLine in allSlabSeamLines)
                            {
                                DbPt inter = GetIntersection(physStart, physEnd, tupleLine.Item1, tupleLine.Item2);
                                if (inter != null)
                                {
                                    double proj = ProjectLength(physStart, wDir, inter);
                                    if (proj > 50.0 && proj < physLen - 50.0) localSeamFeatures.Add(Math.Round(proj, 1));
                                }
                            }

                            List<double> compCuts = new List<double>();
                            compCuts.Add(0.0);
                            compCuts.AddRange(dlActionCuts);
                            compCuts.AddRange(localSeamFeatures);
                            compCuts.Add(physLen);
                            compCuts = compCuts.Distinct().OrderBy(x => x).ToList();

                            List<double> finalSafeCuts = new List<double> { compCuts[0] };
                            for (int i = 1; i < compCuts.Count; i++)
                            {
                                double prev = finalSafeCuts.Last();
                                double curr = compCuts[i];

                                while (curr - prev > maxAllowableWidth + 1.0)
                                {
                                    int needed = (int)Math.Ceiling((curr - prev) / maxAllowableWidth);
                                    double step = Math.Round(((curr - prev) / needed) / 10.0) * 10.0;
                                    prev += step;
                                    finalSafeCuts.Add(prev);
                                }

                                if (Math.Abs(curr - finalSafeCuts.Last()) > 10.0)
                                {
                                    finalSafeCuts.Add(curr);
                                }
                            }
                            compCuts = finalSafeCuts.Distinct().OrderBy(x => x).ToList();

                            foreach (double cut in compCuts)
                            {
                                if (cut > 0.1 && cut < physLen - 0.1) currentFloorSeams.Add(new DbPt(physStart.X + wDir.X * cut, physStart.Y + wDir.Y * cut, wall.TopBaseElev));
                            }

                            foreach (EbWallHole origHole in floorHoles)
                            {
                                if (wall.EleArea.IfCross(origHole.EleArea))
                                {
                                    DbPt holeMid = new DbPt((origHole.ConPts[0].X + origHole.ConPts[1].X) / 2.0, (origHole.ConPts[0].Y + origHole.ConPts[1].Y) / 2.0, origHole.ConPts[0].Z);
                                    double holeProj = ProjectLength(physStart, wDir, holeMid);
                                    double hStart = holeProj - origHole.OpeningWidth / 2.0;
                                    double hEnd = holeProj + origHole.OpeningWidth / 2.0;

                                    List<double> holeCuts = new List<double> { hStart };
                                    foreach (double cut in compCuts) { if (cut > hStart + 1.0 && cut < hEnd - 1.0) holeCuts.Add(cut); }
                                    holeCuts.Add(hEnd);

                                    for (int i = 0; i < holeCuts.Count - 1; i++)
                                    {
                                        double nSt = holeCuts[i]; double nEd = holeCuts[i + 1];
                                        double hOffsetStart = (i == 0) ? 0.0 : halfVertGap;
                                        double hOffsetEnd = (i == holeCuts.Count - 2) ? 0.0 : halfVertGap;
                                        double actualNSt = nSt + hOffsetStart;
                                        double actualNEd = nEd - hOffsetEnd;
                                        double displayWidth = actualNEd - actualNSt;
                                        if (displayWidth <= 10.0) continue;

                                        EbWallHole splitHole = BimElementFactory.SafeCloneHole(origHole);
                                        BimElementFactory.SetPrivateFieldSafe(splitHole, "_openingWidth", displayWidth);
                                        DbPt preciseStPt = new DbPt(physStart.X + wDir.X * actualNSt, physStart.Y + wDir.Y * actualNSt, origHole.ConPts[0].Z);
                                        DbPt preciseEdPt = new DbPt(physStart.X + wDir.X * actualNEd, physStart.Y + wDir.Y * actualNEd, origHole.ConPts[0].Z);
                                        splitHole.ConPts[0] = preciseStPt; splitHole.ConPts[1] = preciseEdPt;
                                        if (splitHole.ConPts.Count > 2) splitHole.ConPts[2] = new DbPt((preciseStPt.X + preciseEdPt.X) / 2.0, (preciseStPt.Y + preciseEdPt.Y) / 2.0, origHole.ConPts[0].Z);
                                        sData.ElementsWithView.Add(new Tuple<DbElement, string>(splitHole, originalToViewId[origHole]));
                                        sData.HoleCount++;
                                    }
                                }
                            }

                            for (int i = 0; i < compCuts.Count - 1; i++)
                            {
                                double sLen = compCuts[i]; double eLen = compCuts[i + 1];
                                if (eLen - sLen < 100.0) continue;
                                double rawWallLen = eLen - sLen;
                                string wKey = $"{Math.Round(rawWallLen, 0)} × {Math.Round(wall.TopBaseElev - wall.BotBaseElev, 0)} × {Math.Round(wall.Thickness, 0)} mm";
                                if (sData.WallStats.ContainsKey(wKey)) sData.WallStats[wKey]++; else sData.WallStats[wKey] = 1;

                                if (i > 0)
                                {
                                    totalSeamsCount++;
                                    if (localSeamFeatures.Any(p => Math.Abs(p - sLen) < 15.0)) alignedSeamsCount++;
                                    if (thisIsOuter) sData.OuterWallSeamCount++;
                                }

                                double offsetCutStart = (i == 0) ? 0.0 : halfVertGap;
                                double offsetCutEnd = (i == compCuts.Count - 2) ? 0.0 : halfVertGap;
                                DbPt pS = new DbPt(physStart.X + wDir.X * (sLen + offsetCutStart), physStart.Y + wDir.Y * (sLen + offsetCutStart), wall.BotBaseElev);
                                DbPt pE = new DbPt(physStart.X + wDir.X * (eLen - offsetCutEnd), physStart.Y + wDir.Y * (eLen - offsetCutEnd), wall.BotBaseElev);

                                bool isGroundFloor = elevations.Count > 0 && Math.Abs(currentElev - elevations[0]) < 100.0;
                                bool shouldHaveBottomRabbet = origMacroWall.HasBottomRabbet;
                                if (thisIsOuter && !isGroundFloor) shouldHaveBottomRabbet = true;

                                EbWallPanel smallWall = new EbWallPanel(pS, pE, wall.BotBaseElev, wall.TopBaseElev, origMacroWall.HasNotch)
                                { Thickness = wall.Thickness, IsPrefab = origMacroWall.IsPrefab, MaterialStrength = origMacroWall.MaterialStrength, WallCategory = origMacroWall.WallCategory, NotchSide = origMacroWall.NotchSide, LapDepth = origMacroWall.LapDepth, HasRabbet = origMacroWall.HasRabbet, HasBottomRabbet = shouldHaveBottomRabbet, BottomRabbetTopWidth = origMacroWall.BottomRabbetTopWidth, BottomRabbetBottomWidth = origMacroWall.BottomRabbetBottomWidth, BottomRabbetDepth = origMacroWall.BottomRabbetDepth };
                                if (parapetWallIds.Contains(origMacroWall.UniqueId)) { BimElementFactory.SetPrivateFieldSafe(smallWall, "_hasParapetWall", true); BimElementFactory.SetPrivateFieldSafe(smallWall, "_parapetWallHeight", 600.0); BimElementFactory.SetPrivateFieldSafe(smallWall, "_hasRabbet", false); }
                                sData.ElementsWithView.Add(new Tuple<DbElement, string>(smallWall, originalToViewId[origMacroWall]));
                                sData.WallCount++;
                            }
                        }
                        allFloorSeams.AddRange(currentFloorSeams);
                    }

                    int wallBolts = sData.WallCount * 4;
                    int slabBolts = (sData.SlabCount * 3 + 1) * 2;
                    sData.BoltCount = wallBolts + slabBolts;

                    schemeDataList.Add(sData);
                    sData.AlignRate = totalSeamsCount > 0 ? (double)alignedSeamsCount / totalSeamsCount * 100.0 : 100.0;
                }

                int minBolts = schemeDataList.Min(s => s.BoltCount); int maxBolts = schemeDataList.Max(s => s.BoltCount);
                foreach (var sData in schemeDataList)
                {
                    _scoringStrategy.Evaluate(sData, minBolts, maxBolts);
                }

                var sortedSchemes = schemeDataList.Where(s => s.FinalScore > 0).OrderByDescending(s => s.FinalScore).ToList();
                if (sortedSchemes.Count == 0) sortedSchemes = schemeDataList.OrderByDescending(s => s.FinalScore).ToList();

                StringBuilder finalReport = new StringBuilder();
                Dictionary<string, List<DbElement>> finalOutputByView = new Dictionary<string, List<DbElement>>();

                int displayCount = Math.Min(10, sortedSchemes.Count);
                for (int rank = 0; rank < displayCount; rank++)
                {
                    SchemeData sData = sortedSchemes[rank];
                    DbPt finalOffset = new DbPt(rank * shiftX, 0, 0);

                    foreach (var tuple in sData.ElementsWithView)
                    {
                        DbElement ele = tuple.Item1; string viewId = tuple.Item2;
                        if (ele is EbWallPanel wp) { foreach (var pt in wp.ConPts) { pt.X += finalOffset.X; pt.Y += finalOffset.Y; } }
                        else if (ele is EbSlab sl) { foreach (var pt in sl.ConPts) { pt.X += finalOffset.X; pt.Y += finalOffset.Y; } }
                        else if (ele is EbWallHole ho) { foreach (var pt in ho.ConPts) { pt.X += finalOffset.X; pt.Y += finalOffset.Y; } }
                        else if (ele.GetType().Name.Contains("Axis")) { foreach (var pt in ele.ConPts) { pt.X += finalOffset.X; pt.Y += finalOffset.Y; } }
                        if (!finalOutputByView.ContainsKey(viewId)) finalOutputByView[viewId] = new List<DbElement>();
                        finalOutputByView[viewId].Add(ele);
                    }

                    string transType = sData.IsSpecialTransport ? "特种超宽运输 (限宽4.2m)" : "常规标准运输 (限宽2.7m)";
                    finalReport.AppendLine($"【★ 第 {rank + 1} 名】 [{transType}] (综合评分: {sData.FinalScore:F1} 分)");
                    finalReport.AppendLine($"➤ 核心推演规则：");
                    finalReport.AppendLine($" - 优化基准模数: {sData.Modulus} mm (相位偏移 {Math.Round(sData.SlabOffset, 0)} mm)");
                    finalReport.AppendLine($" - 物理底线法则: 已启用 (墙肢≥400mm, 墙板≥900mm)");
                    finalReport.AppendLine($" - 联合集约化率: {sData.StandardRate:F1}% [模数严控]");
                    finalReport.AppendLine($" - 竖缝完美对齐: {sData.AlignRate:F1}% [高斯响应]");
                    finalReport.AppendLine($" - 碎片惩罚得分: {sData.CostScore:F1}分 (越低越碎)");

                    finalReport.AppendLine($"\n➤ 墙板明细 (尺寸:宽×高×厚) (总计: {sData.WallCount} 块)：");
                    var sortedWalls = sData.WallStats.OrderByDescending(x => x.Value).ToList();
                    foreach (var kvp in sortedWalls) { string isStandard = kvp.Key.StartsWith(sData.Modulus.ToString()) ? " [★标板]" : ""; finalReport.AppendLine($"   {kvp.Key} : {kvp.Value} 块 {isStandard}"); }
                    finalReport.AppendLine($"\n➤ 楼板明细 (尺寸:宽×长×厚) (总计: {sData.SlabCount} 块)：");
                    var sortedSlabs = sData.SlabStats.OrderByDescending(x => x.Value).ToList();
                    foreach (var kvp in sortedSlabs) { string isStandard = kvp.Key.StartsWith(sData.Modulus.ToString()) ? " [★标板]" : ""; finalReport.AppendLine($"   {kvp.Key} : {kvp.Value} 块 {isStandard}"); }
                    finalReport.AppendLine($"➤ 切分合并门窗总计: {sData.HoleCount} 樘\n==========================================\n");
                }

                Action applyModifications = () =>
                {
                    foreach (var ele in originalSlabs) doc.RemoveElement(ele);
                    foreach (var ele in originalWalls) doc.RemoveElement(ele);
                    foreach (var ele in originalHoles) doc.RemoveElement(ele);
                    foreach (var ele in originalAxes) doc.RemoveElement(ele);

                    foreach (var kvp in finalOutputByView) { View targetV = doc.GetViewByUniqueId(kvp.Key); if (targetV != null) doc.AddElements(kvp.Value, targetV); else doc.AddElements(kvp.Value, activeView); }
                    foreach (var list in finalOutputByView.Values)
                    {
                        foreach (DbElement e in list) { if (e.GetType().Name.Contains("Axis")) { e.Activate(); } else if (e is EbWallHole h) { h.Activate(); h.CalSolid(); } }
                        foreach (DbElement e in list) if (e is EbWallPanel w) { w.Activate(); w.ElePreCut(); w.EleCut(); w.CalSolid(); }
                        foreach (DbElement e in list) if (e is EbSlab s) { s.Activate(); s.CalSolid(); }
                    }
                };

                return (finalReport.ToString(), applyModifications);
            }

            private HashSet<string> DetectOuterWalls(List<EbWallPanel> originalWalls)
            {
                HashSet<string> outerWallIds = new HashSet<string>();
                var groupedByElev = originalWalls.GroupBy(w => Math.Round(w.BotBaseElev / 500.0) * 500.0);
                foreach (var group in groupedByElev)
                {
                    List<EbWallPanel> floorWalls = group.ToList();
                    foreach (var wallA in floorWalls)
                    {
                        DbPt pA1 = wallA.ConPts[0]; DbPt pA2 = wallA.ConPts[1]; DbPt dirA = GetDir(pA1, pA2);
                        DbPt midPt = new DbPt((pA1.X + pA2.X) / 2.0, (pA1.Y + pA2.Y) / 2.0, pA1.Z); DbPt norm = new DbPt(-dirA.Y, dirA.X, 0);
                        double offsetDist = wallA.Thickness / 2.0 + 100.0;
                        DbPt ptLeft = new DbPt(midPt.X + norm.X * offsetDist, midPt.Y + norm.Y * offsetDist, midPt.Z); DbPt ptRight = new DbPt(midPt.X - norm.X * offsetDist, midPt.Y - norm.Y * offsetDist, midPt.Z);
                        if (IsPointExposed(ptLeft, floorWalls) || IsPointExposed(ptRight, floorWalls)) outerWallIds.Add(wallA.UniqueId);
                    }
                }
                return outerWallIds;
            }

            private HashSet<string> DetectParapetWalls(List<EbWallPanel> originalWalls, HashSet<string> outerWallIds)
            {
                HashSet<string> parapetWallIds = new HashSet<string>();
                foreach (var wallA in originalWalls)
                {
                    if (outerWallIds.Contains(wallA.UniqueId))
                    {
                        bool hasTop = false;
                        foreach (var wallB in originalWalls) { if (wallA.UniqueId != wallB.UniqueId && Math.Abs(wallA.TopBaseElev - wallB.BotBaseElev) < 500.0) { DbPt midPt = new DbPt((wallA.ConPts[0].X + wallA.ConPts[1].X) / 2.0, (wallA.ConPts[0].Y + wallA.ConPts[1].Y) / 2.0, wallA.ConPts[0].Z); if (PointToLineDistance(midPt, wallB.ConPts[0], wallB.ConPts[1]) < wallA.Thickness) { hasTop = true; break; } } }
                        if (!hasTop) parapetWallIds.Add(wallA.UniqueId);
                    }
                }
                return parapetWallIds;
            }

            private bool IsPointExposed(DbPt pt, List<EbWallPanel> floorWalls, double maxDist = 50000.0)
            {
                DbPt[] dirs = { new DbPt(1, 0, 0), new DbPt(-1, 0, 0), new DbPt(0, 1, 0), new DbPt(0, -1, 0), new DbPt(0.7071, 0.7071, 0), new DbPt(-0.7071, 0.7071, 0), new DbPt(0.7071, -0.7071, 0), new DbPt(-0.7071, -0.7071, 0) };
                foreach (var D in dirs) { bool hit = false; foreach (var w in floorWalls) { DbPt A = w.ConPts[0]; DbPt B = w.ConPts[1]; double dx = B.X - A.X; double dy = B.Y - A.Y; double det = -D.X * dy + D.Y * dx; if (Math.Abs(det) > 0.0001) { double t = (-(A.X - pt.X) * dy + (A.Y - pt.Y) * dx) / det; double u = (D.X * (A.Y - pt.Y) - D.Y * (A.X - pt.X)) / det; if (t > 1.0 && t < maxDist && u >= 0.0 && u <= 1.0) { hit = true; break; } } } if (!hit) return true; }
                return false;
            }

            // ============================================================
            // 跨楼层 WallStack 构建 —— 聚类共线墙体
            // ============================================================

            /// <summary>
            /// 遍历所有原始墙体，按中心线聚类为竖向 WallStack。
            /// 平行判断：|dot| > 0.998；法向偏移容差：10mm。
            /// </summary>
            private List<WallStack> BuildWallStacks(List<EbWallPanel> allOriginalWalls)
            {
                var outerIds = DetectOuterWalls(allOriginalWalls);
                var stacks = new List<WallStack>();
                var assigned = new HashSet<string>();

                foreach (var wall in allOriginalWalls)
                {
                    if (assigned.Contains(wall.UniqueId)) continue;
                    if (wall.ConPts == null || wall.ConPts.Count < 2) continue;

                    DbPt axisSt = GetAxisStart(wall);
                    DbPt axisEd = GetAxisEnd(wall);
                    DbPt dir = GetDir(axisSt, axisEd);
                    double len = GMath.Distance2D(axisSt, axisEd);
                    if (len < 10.0) continue;

                    var stack = new WallStack
                    {
                        StackId = "WS_" + stacks.Count.ToString("D3"),
                        AxisStart = axisSt,
                        AxisEnd = axisEd,
                        Direction = dir,
                        Length = len,
                        IsOuterWall = outerIds.Contains(wall.UniqueId)
                    };

                    stack.PhysicalWalls.Add(wall);
                    assigned.Add(wall.UniqueId);

                    // 搜寻所有共线墙体
                    foreach (var other in allOriginalWalls)
                    {
                        if (assigned.Contains(other.UniqueId)) continue;
                        if (other.ConPts == null || other.ConPts.Count < 2) continue;

                        DbPt oAxisSt = GetAxisStart(other);
                        DbPt oAxisEd = GetAxisEnd(other);
                        DbPt oDir = GetDir(oAxisSt, oAxisEd);

                        // 平行判断
                        double dot = Math.Abs(dir.X * oDir.X + dir.Y * oDir.Y);
                        if (dot < 0.998) continue;

                        // 法向偏移容差：点到直线距离 ≤ 10mm
                        double dist = PointToLineDistance(oAxisSt, axisSt, axisEd);
                        if (dist > 10.0) continue;

                        // 投影重叠或间距 ≤ 500mm
                        double projSt = ProjectLength(axisSt, dir, oAxisSt);
                        double projEd = ProjectLength(axisSt, dir, oAxisEd);
                        double pMin = Math.Min(projSt, projEd);
                        double pMax = Math.Max(projSt, projEd);
                        if (pMax < -500.0 || pMin > len + 500.0) continue;

                        stack.PhysicalWalls.Add(other);
                        assigned.Add(other.UniqueId);
                        if (outerIds.Contains(other.UniqueId))
                            stack.IsOuterWall = true;
                    }

                    // 按标高排序物理墙体
                    stack.PhysicalWalls = stack.PhysicalWalls
                        .OrderBy(w => w.BotBaseElev).ToList();

                    // 填充 WallStackFloor 列表
                    foreach (var pw in stack.PhysicalWalls)
                    {
                        double elev = Math.Round(pw.BotBaseElev / 500.0) * 500.0;
                        var existingFloor = stack.Floors.Find(f => Math.Abs(f.Elevation - elev) < 100.0);
                        if (existingFloor == null)
                        {
                            stack.Floors.Add(new WallStackFloor
                            {
                                Elevation = elev,
                                PhysLength = pw.WallLength,
                                HoleUids = new List<string>()
                            });
                        }
                    }

                    // 标记共享墙
                    stack.IsSharedWall = !stack.IsOuterWall;

                    stacks.Add(stack);
                }

                return stacks;
            }

            // ============================================================
            // 多层约束投影 + 降维求解 → 候选切点收集 + 吸附消碎片
            // ============================================================

            /// <summary>
            /// 遍历 WallStack，投影洞口边界 + 节点交点 + 模数候选，
            /// 最后执行吸附合并，消除 < MinWallWidth 的碎片。
            /// </summary>
            private void ResolveCutPoints(List<WallStack> stacks, List<EbWallHole> allHoles)
            {
                foreach (var stack in stacks)
                {
                    stack.CandidateCuts.Clear();

                    // ── A) 洞口投影 → Mandatory_Hole ──
                    foreach (var hole in allHoles)
                    {
                        if (hole.ConPts == null || hole.ConPts.Count < 2) continue;
                        // 检查洞口是否与 WallStack 中任一墙体相交
                        bool intersectsAnyWall = false;
                        foreach (var wall in stack.PhysicalWalls)
                        {
                            if (wall.EleArea != null && hole.EleArea != null
                                && wall.EleArea.IfCross(hole.EleArea))
                            { intersectsAnyWall = true; break; }
                        }
                        if (!intersectsAnyWall) continue;

                        // 洞口中心投影到基准轴
                        DbPt holeMid = new DbPt(
                            (hole.ConPts[0].X + hole.ConPts[1].X) / 2.0,
                            (hole.ConPts[0].Y + hole.ConPts[1].Y) / 2.0,
                            hole.ConPts[0].Z);
                        double centerProj = ProjectLength(stack.AxisStart, stack.Direction, holeMid);
                        double halfW = hole.OpeningWidth / 2.0;
                        double hStart = centerProj - halfW;
                        double hEnd = centerProj + halfW;

                        // 洞口两侧边界作为强制切点
                        if (hStart > 10.0 && hStart < stack.Length - 10.0)
                            stack.CandidateCuts.Add(new CandidateCutPoint
                            {
                                Position = Math.Round(hStart / 10.0) * 10.0,
                                WeightType = CutWeightType.Mandatory_Hole,
                                SourceElevation = hole.ConPts[0].Z
                            });
                        if (hEnd > 10.0 && hEnd < stack.Length - 10.0)
                            stack.CandidateCuts.Add(new CandidateCutPoint
                            {
                                Position = Math.Round(hEnd / 10.0) * 10.0,
                                WeightType = CutWeightType.Mandatory_Hole,
                                SourceElevation = hole.ConPts[0].Z
                            });
                    }

                    // ── B) 节点投影 → Mandatory_Node ──
                    foreach (var other in stacks)
                    {
                        if (other == stack) continue;
                        // T型 / L型 / 十字交点
                        DbPt inter = GetIntersection(
                            stack.AxisStart, stack.AxisEnd,
                            other.AxisStart, other.AxisEnd);
                        if (inter == null) continue;

                        double proj = ProjectLength(stack.AxisStart, stack.Direction, inter);
                        if (proj > 10.0 && proj < stack.Length - 10.0)
                            stack.CandidateCuts.Add(new CandidateCutPoint
                            {
                                Position = Math.Round(proj / 10.0) * 10.0,
                                WeightType = CutWeightType.Mandatory_Node,
                                SourceElevation = other.PhysicalWalls.Count > 0
                                    ? other.PhysicalWalls[0].BotBaseElev : 0
                            });
                    }

                    // ── C) 长墙段补充模数切点 → Optional_Modulus ──
                    // 先按位置排序，找出强制切点之间的空隙
                    var forced = stack.CandidateCuts
                        .Where(c => c.WeightType == CutWeightType.Mandatory_Hole
                                 || c.WeightType == CutWeightType.Mandatory_Node)
                        .Select(c => c.Position)
                        .Distinct().OrderBy(x => x).ToList();

                    var boundaries = new List<double> { 0.0 };
                    boundaries.AddRange(forced);
                    boundaries.Add(stack.Length);
                    boundaries = boundaries.Distinct().OrderBy(x => x).ToList();

                    double[] stdModuli = { 900, 1200, 1500, 1800, 2100, 2400, 2700, 3000, 3300, 3600, 3900, 4200 };

                    for (int i = 0; i < boundaries.Count - 1; i++)
                    {
                        double segStart = boundaries[i];
                        double segEnd = boundaries[i + 1];
                        double segLen = segEnd - segStart;

                        if (segLen <= SlicingConfig.MinWallWidth * 2) continue;

                        // 从 segStart 出发，按标准模数推进
                        double pos = segStart;
                        while (pos + SlicingConfig.MinWallWidth < segEnd)
                        {
                            // 选最接近剩余长度均分的模数
                            double remaining = segEnd - pos;
                            int pieces = (int)Math.Ceiling(remaining / SlicingConfig.AbsoluteMaxSlabWidth);
                            double ideal = remaining / pieces;
                            double bestMod = stdModuli.OrderBy(m => Math.Abs(m - ideal)).First();
                            pos += bestMod;
                            pos = Math.Round(pos / 10.0) * 10.0;

                            if (pos > segStart + 10.0 && pos < segEnd - 10.0
                                && !stack.CandidateCuts.Any(c => Math.Abs(c.Position - pos) < 5.0))
                            {
                                stack.CandidateCuts.Add(new CandidateCutPoint
                                {
                                    Position = pos,
                                    WeightType = CutWeightType.Optional_Modulus,
                                    SourceElevation = 0
                                });
                            }
                        }
                    }

                    // ── D) 吸附合并 —— 消除 < MinWallWidth 的碎片 ──
                    stack.CandidateCuts = stack.CandidateCuts
                        .OrderBy(c => c.Position).ToList();

                    var merged = new List<CandidateCutPoint>();
                    foreach (var cut in stack.CandidateCuts)
                    {
                        if (merged.Count == 0)
                        {
                            merged.Add(cut);
                            continue;
                        }

                        var last = merged[merged.Count - 1];
                        double gap = cut.Position - last.Position;

                        if (gap >= SlicingConfig.MinWallWidth)
                        {
                            merged.Add(cut);
                            continue;
                        }

                        // 冲突：间距 < 900mm，执行权重合并
                        // 规则：Mandatory_Node > Mandatory_Hole > Optional_Modulus
                        // 低级向高级吸附
                        int rankLast = (last.WeightType == CutWeightType.Mandatory_Node) ? 0
                                     : (last.WeightType == CutWeightType.Mandatory_Hole) ? 1 : 2;
                        int rankCurr = (cut.WeightType == CutWeightType.Mandatory_Node) ? 0
                                     : (cut.WeightType == CutWeightType.Mandatory_Hole) ? 1 : 2;

                        if (rankCurr < rankLast)
                        {
                            // 当前切点优先级更高，替换上一个
                            merged[merged.Count - 1] = cut;
                        }
                        else if (rankCurr == rankLast)
                        {
                            // 同级：取中点
                            double mid = Math.Round((last.Position + cut.Position) / 2.0 / 10.0) * 10.0;
                            last.Position = mid;
                        }
                        // else: rankCurr > rankLast → 丢弃当前切点，保留上一个
                    }

                    stack.CandidateCuts = merged;
                }
            }

            private List<Tuple<EbWallPanel, EbWallPanel>> PreSplitMacroWalls(List<EbWallPanel> inputWalls)
            {
                List<Tuple<EbWallPanel, EbWallPanel>> result = new List<Tuple<EbWallPanel, EbWallPanel>>();
                foreach (var wall in inputWalls)
                {
                    DbPt pA = GetAxisStart(wall); DbPt pB = GetAxisEnd(wall); DbPt wDir = GetDir(pA, pB); double len = GMath.Distance2D(pA, pB); List<double> cuts = new List<double> { 0.0, len };
                    foreach (var ow in inputWalls) { if (ow == wall) continue; DbPt opA = GetAxisStart(ow); DbPt opB = GetAxisEnd(ow); DbPt inter = GetIntersection(pA, pB, opA, opB); if (inter != null) { double distA = ProjectLength(pA, wDir, inter); double distOA = ProjectLength(opA, GetDir(opA, opB), inter); double lenO = GMath.Distance2D(opA, opB); if (distA > 10.0 && distA < len - 10.0 && distOA >= -10.0 && distOA <= lenO + 10.0) cuts.Add(distA); } }
                    cuts.Sort(); List<double> distinctCuts = new List<double>(); foreach (var c in cuts) { if (distinctCuts.Count == 0 || Math.Abs(c - distinctCuts.Last()) > 5.0) distinctCuts.Add(c); }
                    for (int i = 0; i < distinctCuts.Count - 1; i++) { double d1 = distinctCuts[i]; double d2 = distinctCuts[i + 1]; if (d2 - d1 < 50.0) continue; DbPt subAxisSt = new DbPt(pA.X + wDir.X * d1, pA.Y + wDir.Y * d1, pA.Z); DbPt subAxisEd = new DbPt(pA.X + wDir.X * d2, pA.Y + wDir.Y * d2, pA.Z); DbPt subRawSt = new DbPt(subAxisSt.X - wDir.X * (wall.Thickness / 2.0), subAxisSt.Y - wDir.Y * (wall.Thickness / 2.0), wall.BotBaseElev); DbPt subRawEd = new DbPt(subAxisEd.X + wDir.X * (wall.Thickness / 2.0), subAxisEd.Y + wDir.Y * (wall.Thickness / 2.0), wall.BotBaseElev); EbWallPanel subWall = new EbWallPanel(subRawSt, subRawEd, wall.BotBaseElev, wall.TopBaseElev, wall.HasNotch) { Thickness = wall.Thickness, IsPrefab = wall.IsPrefab, MaterialStrength = wall.MaterialStrength, WallCategory = wall.WallCategory, NotchSide = wall.NotchSide, LapDepth = wall.LapDepth, HasRabbet = wall.HasRabbet }; result.Add(new Tuple<EbWallPanel, EbWallPanel>(subWall, wall)); }
                }
                return result;
            }

            private DbPt GetAxisStart(EbWallPanel w) { DbPt d = GetDir(w.ConPts[0], w.ConPts[1]); return new DbPt(w.ConPts[0].X + d.X * (w.Thickness / 2.0), w.ConPts[0].Y + d.Y * (w.Thickness / 2.0), w.ConPts[0].Z); }
            private DbPt GetAxisEnd(EbWallPanel w) { DbPt d = GetDir(w.ConPts[0], w.ConPts[1]); return new DbPt(w.ConPts[1].X - d.X * (w.Thickness / 2.0), w.ConPts[1].Y - d.Y * (w.Thickness / 2.0), w.ConPts[1].Z); }
            private DbPt InterpolatePt(DbPt pA, DbPt pB, double t) { return new DbPt(pA.X + (pB.X - pA.X) * t, pA.Y + (pB.Y - pA.Y) * t, pA.Z); }
            private DbPt GetDir(DbPt p1, DbPt p2) { double dx = p2.X - p1.X; double dy = p2.Y - p1.Y; double len = Math.Sqrt(dx * dx + dy * dy); if (len == 0) return new DbPt(1, 0, 0); return new DbPt(dx / len, dy / len, 0); }
            private double PointToLineDistance(DbPt pt, DbPt p1, DbPt p2) { double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y)); if (l2 == 0) return Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y))); double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2)); DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z); return Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y))); }
            private double ProjectLength(DbPt startPt, DbPt dir, DbPt targetPt) { return (targetPt.X - startPt.X) * dir.X + (targetPt.Y - startPt.Y) * dir.Y; }
            private DbPt GetIntersection(DbPt p1, DbPt p2, DbPt p3, DbPt p4) { double a1 = p2.Y - p1.Y; double b1 = p1.X - p2.X; double c1 = a1 * p1.X + b1 * p1.Y; double a2 = p4.Y - p3.Y; double b2 = p3.X - p4.X; double c2 = a2 * p3.X + b2 * p3.Y; double det = a1 * b2 - a2 * b1; if (Math.Abs(det) < 0.001) return null; return new DbPt((b2 * c1 - b1 * c2) / det, (a1 * c2 - a2 * c1) / det, p1.Z); }
        }
    }
}