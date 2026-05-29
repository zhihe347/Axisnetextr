using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    [CommandType("Complex", "10. 墙-楼板-墙连接节点")]
    public class Cmd_10_WallSlabJoint : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            if (PlugIn_WallSlabJoint._inst != null) { PlugIn_WallSlabJoint._inst.Activate(); return Result.Succeeded; }
            commandData.UI.RunInMainThread(() => { try { new PlugIn_WallSlabJoint(commandData).Show(); } catch { } });
            return Result.Succeeded;
        }

        public class WallSlabEngine
        {
            private Document doc;
            private UserInterface ui;
            public WallSlabEngine(Document document, UserInterface userInterface) { doc = document; ui = userInterface; }

            private void RegisterTempCutter(DbElement ele)
            {
                EbWallPanel.CommandTempCutters.Add(ele);
                EbSlab.CommandTempCutters.Add(ele);
            }

            public string ExecuteLayout(double strW, double strH, double lW, double leg, double thick, double boltD, double edge, double gE, double gD, double holeD)
            {
                try
                {
                    EbWallPanel.CommandTempCutters.Clear();
                    EbSlab.CommandTempCutters.Clear();

                    Dictionary<string, EbWallPanel> walls = new Dictionary<string, EbWallPanel>();
                    Dictionary<string, EbSlab> slabs = new Dictionary<string, EbSlab>();
                    List<EbWallHole> allHoles = new List<EbWallHole>();
                    List<EbSlabPlate> allSlabPlates = new List<EbSlabPlate>();
                    Dictionary<string, View> vMap = new Dictionary<string, View>();

                    Action<View> scan = (v) => {
                        if (v == null) return;
                        foreach (DbElement ele in doc.GetElements(v))
                        {
                            if (ele is EbWallPanel wp && wp.ConPts.Count >= 2) { walls[wp.UniqueId] = wp; vMap[wp.UniqueId] = v; }
                            if (ele.GetType().Name == "EbSlab" && ele is EbSlab sl && sl.ConPts.Count >= 4) slabs[sl.UniqueId] = sl;
                            if (ele is EbWallHole hole && hole.ConPts.Count >= 2) { allHoles.Add(hole); }
                            if (ele is EbSlabPlate sp && sp.ConPts.Count >= 3) { allSlabPlates.Add(sp); }
                        }
                    };

                    scan(doc.ActiveView2D);
                    var views = doc.GetViews(ViewFilter.FloorView);
                    if (views != null) foreach (var v in views) scan(doc.GetViewByUniqueId(v.UniqueId));

                    if (walls.Count < 1 || slabs.Count < 1) return "⚠️ 扫描完毕：未找到有效墙板或楼板。";

                    // 楼板按标高预分组，避免每个墙板全量过滤
                    var slabsByElev = new Dictionary<double, List<EbSlab>>();
                    foreach (var s in slabs.Values)
                    {
                        double key = Math.Round(s.Elevation / 50.0) * 50.0;
                        if (!slabsByElev.ContainsKey(key)) slabsByElev[key] = new List<EbSlab>();
                        slabsByElev[key].Add(s);
                    }

                    int count = 0; HashSet<string> done = new HashSet<string>();
                    HashSet<string> affectedWalls = new HashSet<string>();
                    HashSet<string> affectedSlabs = new HashSet<string>();

                    foreach (var lowWall in walls.Values)
                    {
                        DbPt L1 = lowWall.ConPts[0]; DbPt L2 = lowWall.ConPts[lowWall.ConPts.Count - 2];
                        double wLen = GMath.Distance2D(L1, L2);
                        if (wLen < 1.0) continue;

                        DbPt dirW = GetDir(L1, L2);
                        DbPt normLeft = new DbPt(-dirW.Y, dirW.X, 0);
                        DbPt nInner = (lowWall.NotchSide == NotchSideType.左侧) ? normLeft : new DbPt(-normLeft.X, -normLeft.Y, 0);
                        DbPt nOuter = new DbPt(-nInner.X, -nInner.Y, 0);

                        // 找上层墙 + 收集所有上层墙板拼缝排除区
                        EbWallPanel upWall = null;
                        List<Tuple<double, double>> upperSeamZones = new List<Tuple<double, double>>();
                        foreach (var w in walls.Values)
                        {
                            if (w == lowWall || Math.Abs(w.BotBaseElev - lowWall.TopBaseElev) > 500.0) continue;
                            DbPt U1 = w.ConPts[0]; DbPt U2 = w.ConPts[w.ConPts.Count - 2];
                            if (GMath.Distance2D(U1, U2) < 1.0) continue;
                            DbPt dirU = GetDir(U1, U2);
                            if (Math.Abs(dirW.X * dirU.X + dirW.Y * dirU.Y) < 0.95) continue;
                            double latDist = Math.Abs((U1.X - L1.X) * normLeft.X + (U1.Y - L1.Y) * normLeft.Y);
                            if (latDist > 200.0) continue;

                            double projU1 = (U1.X - L1.X) * dirW.X + (U1.Y - L1.Y) * dirW.Y;
                            double projU2 = (U2.X - L1.X) * dirW.X + (U2.Y - L1.Y) * dirW.Y;
                            double uMin = Math.Min(projU1, projU2);
                            double uMax = Math.Max(projU1, projU2);
                            if (Math.Min(wLen, uMax) - Math.Max(0, uMin) > 100.0)
                            {
                                if (upWall == null) upWall = w;
                                // 上层墙板内部拼缝端部加入排除区（±minEnd），拐角端由cornerMargin处理
                                double seamMargin = 200.0;
                                if (uMin > 10) upperSeamZones.Add(new Tuple<double, double>(uMin - seamMargin, uMin + seamMargin));
                                if (uMax < wLen - 10) upperSeamZones.Add(new Tuple<double, double>(uMax - seamMargin, uMax + seamMargin));
                            }
                        }

                        double elevKey = Math.Round(lowWall.TopBaseElev / 50.0) * 50.0;
                        List<EbSlab> nearSlabs = new List<EbSlab>();
                        for (double dk = -500.0; dk <= 500.0; dk += 50.0)
                            if (slabsByElev.TryGetValue(elevKey + dk, out var grp)) nearSlabs.AddRange(grp);
                        nearSlabs = nearSlabs.Where(s => Math.Abs(s.Elevation - lowWall.TopBaseElev) < 500.0).ToList();

                        // 楼梯间：无楼板但上下墙都存在 → 内外侧对称布置直钢板
                        if (nearSlabs.Count == 0)
                        {
                            if (upWall == null) continue;

                            double stairBoltStep = strW * 0.6;
                            double stairMinEndWall = Math.Ceiling((165.0 + stairBoltStep / 2.0) / 10.0) * 10.0;
                            double stairMinEnd = stairMinEndWall;

                            List<double> stairOffs = new List<double>();
                            if (wLen < strW + 100.0) continue;
                            if (wLen <= 2 * stairMinEnd || wLen < 1500.0) { stairOffs.Add(wLen / 2.0); }
                            else
                            {
                                double stairAvail = wLen - 2 * stairMinEnd;
                                int stairN = 1;
                                if (stairAvail > 1500.0) stairN = (int)Math.Ceiling(stairAvail / 1500.0);
                                double stairStep = stairAvail / stairN;
                                for (int k = 0; k <= stairN; k++) stairOffs.Add(stairMinEnd + k * stairStep);
                            }

                            View stairTargetV = vMap[lowWall.UniqueId];
                            affectedWalls.Add(lowWall.UniqueId);
                            affectedWalls.Add(upWall.UniqueId);

                            foreach (double off in stairOffs)
                            {
                                if (off < 50 || off > wLen - 50) continue;
                                DbPt stairWallC = new DbPt(L1.X + dirW.X * off, L1.Y + dirW.Y * off, 0);
                                DbPt stairInner = new DbPt(stairWallC.X + nInner.X * (lowWall.Thickness / 2.0), stairWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                DbPt stairOuter = new DbPt(stairWallC.X + nOuter.X * (lowWall.Thickness / 2.0), stairWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                double stairElev = lowWall.TopBaseElev;

                                AddLongStraightPlate(stairTargetV, stairInner, dirW, nOuter, stairElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                AddLongStraightPlate(stairTargetV, stairOuter, dirW, nInner, stairElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                count++;
                            }
                            continue;
                        }

                        double boltStep = strW * 0.6;
                        double minEndWall = Math.Ceiling((165.0 + boltStep / 2.0) / 10.0) * 10.0;
                        double minEndSlab = Math.Ceiling((150.0 + boltStep / 2.0) / 10.0) * 10.0;
                        double minEnd = Math.Max(minEndWall, minEndSlab);

                        List<Tuple<double, double>> validSegs = new List<Tuple<double, double>> { new Tuple<double, double>(0, wLen) };
                        List<Tuple<double, double>> exclusionZones = new List<Tuple<double, double>>();

                        foreach (var slab in nearSlabs)
                        {
                            for (int i = 0; i < 4; i++)
                            {
                                if (i >= slab.ConPts.Count) break;
                                DbPt pSlabCorner = slab.ConPts[i];
                                double crossDist = Math.Abs((pSlabCorner.X - L1.X) * normLeft.X + (pSlabCorner.Y - L1.Y) * normLeft.Y);
                                if (crossDist < lowWall.Thickness + 200.0)
                                {
                                    double proj = (pSlabCorner.X - L1.X) * dirW.X + (pSlabCorner.Y - L1.Y) * dirW.Y;
                                    if (proj > 10 && proj < wLen - 10)
                                    {
                                        exclusionZones.Add(new Tuple<double, double>(proj - minEndSlab, proj + minEndSlab));
                                    }
                                }
                            }
                        }

                        // 收集上层墙门洞范围：加入排除区切出墙肢，同时保留用于门洞区域布下侧L板
                        List<Tuple<double, double>> doorZones = new List<Tuple<double, double>>();
                        if (upWall != null)
                        {
                            foreach (EbWallHole hole in allHoles)
                            {
                                if (!hole.IsDoor) continue;
                                if (Math.Abs(hole.ConPts[0].Z - upWall.BotBaseElev) > 500.0) continue;
                                if (GMath.Distance2D(hole.ConPts[0], upWall.ConPts[0]) > upWall.WallLength + 100) continue;

                                double hProj0 = (hole.ConPts[0].X - L1.X) * dirW.X + (hole.ConPts[0].Y - L1.Y) * dirW.Y;
                                double hProj1 = (hole.ConPts[1].X - L1.X) * dirW.X + (hole.ConPts[1].Y - L1.Y) * dirW.Y;
                                double hMin = Math.Min(hProj0, hProj1);
                                double hMax = Math.Max(hProj0, hProj1);
                                if (hMin > 10 && hMax < wLen - 10)
                                {
                                    doorZones.Add(new Tuple<double, double>(hMin, hMax));
                                    exclusionZones.Add(new Tuple<double, double>(hMin - 50.0, hMax + 50.0));
                                }
                            }
                        }
                        // 上层墙板拼缝排除区
                        exclusionZones.AddRange(upperSeamZones);

                        foreach (var ex in exclusionZones)
                        {
                            double exSt = ex.Item1;
                            double exEd = ex.Item2;
                            List<Tuple<double, double>> nextSegs = new List<Tuple<double, double>>();
                            foreach (var seg in validSegs)
                            {
                                if (exEd <= seg.Item1 || exSt >= seg.Item2) nextSegs.Add(seg);
                                else
                                {
                                    if (exSt > seg.Item1) nextSegs.Add(new Tuple<double, double>(seg.Item1, exSt));
                                    if (exEd < seg.Item2) nextSegs.Add(new Tuple<double, double>(exEd, seg.Item2));
                                }
                            }
                            validSegs = nextSegs;
                        }

                        // --- 短墙/全排除回退：有效段总长不足时，强制墙中点1个连接 ---
                        double totalValidLen = 0;
                        foreach (var seg in validSegs) totalValidLen += seg.Item2 - seg.Item1;
                        bool hasValidSeg = totalValidLen >= lW + leg;
                        if (!hasValidSeg && wLen >= lW + leg)
                        {
                            double midOff = wLen / 2.0;
                            if (midOff >= 50 && midOff <= wLen - 50)
                            {
                                DbPt midPt = new DbPt(L1.X + dirW.X * midOff, L1.Y + dirW.Y * midOff, 0);
                                EbSlab midI = GetSlabAt(nearSlabs, midPt, nInner, lowWall.Thickness);
                                EbSlab midO = GetSlabAt(nearSlabs, midPt, nOuter, lowWall.Thickness);
                                EbSlab midRef = midI ?? midO;
                                if (midRef != null)
                                {
                                    string midK = Math.Round(midPt.X, 0).ToString() + "_" + Math.Round(midPt.Y, 0).ToString() + "_" + Math.Round(midRef.Elevation, 0).ToString();
                                    if (!done.Contains(midK))
                                    {
                                        done.Add(midK);
                                        double midST = midRef.Thickness, midEL = midRef.Elevation;
                                        DbPt midInner = new DbPt(midPt.X + nInner.X * (lowWall.Thickness / 2.0), midPt.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                        DbPt midOuter = new DbPt(midPt.X + nOuter.X * (lowWall.Thickness / 2.0), midPt.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                        View midTV = vMap[lowWall.UniqueId];
                                        affectedWalls.Add(lowWall.UniqueId);
                                        if (upWall != null) affectedWalls.Add(upWall.UniqueId);
                                        if (midI != null) { affectedSlabs.Add(midI.UniqueId); if (upWall != null) AddL(midTV, midInner, dirW, nOuter, nInner, midEL, midST, lW, leg, thick, boltD, gE, gD, holeD); else AddBottomLAndTopPad(midTV, midInner, dirW, nOuter, nInner, midEL, midST, lW, leg, thick, boltD, edge, gE, gD, holeD); }
                                        if (midO != null) { affectedSlabs.Add(midO.UniqueId); if (upWall != null) AddL(midTV, midOuter, dirW, nInner, nOuter, midEL, midST, lW, leg, thick, boltD, gE, gD, holeD); else AddBottomLAndTopPad(midTV, midOuter, dirW, nInner, nOuter, midEL, midST, lW, leg, thick, boltD, edge, gE, gD, holeD); }
                                        count++;
                                    }
                                }
                            }
                            continue;
                        }

                        // 三点探测判断是否为内墙（25%/50%/75%位置），取多数
                        int innerHits = 0, outerHits = 0;
                        foreach (double ratio in new[] { 0.25, 0.5, 0.75 })
                        {
                            DbPt probePt = new DbPt(L1.X + dirW.X * wLen * ratio, L1.Y + dirW.Y * wLen * ratio, 0);
                            if (GetSlabAt(nearSlabs, probePt, nInner, lowWall.Thickness) != null) innerHits++;
                            if (GetSlabAt(nearSlabs, probePt, nOuter, lowWall.Thickness) != null) outerHits++;
                        }
                        bool isDoubleSided = innerHits >= 2 && outerHits >= 2;

                        // 顶层内墙：上方无墙，Step9已布平钢板，此处对齐布置下侧L板（2D不显示，仅3D受力）
                        if (isDoubleSided && upWall == null)
                        {
                            foreach (var seg in validSegs)
                            {
                                double segSt = seg.Item1, segEd = seg.Item2, segLen = segEd - segSt;
                                if (segLen < lW + leg) continue;
                                var spList = FindSlabPlatesInRange(segSt, segEd, L1, dirW);
                                if (spList.Count == 0)
                                {
                                    // 回退：段中点（墙内表面 + 下L上垫板）
                                    double midOff = segSt + segLen / 2.0;
                                    if (midOff >= 50 && midOff <= wLen - 50)
                                    {
                                        DbPt midW = new DbPt(L1.X + dirW.X * midOff, L1.Y + dirW.Y * midOff, 0);
                                        EbSlab msI = GetSlabAt(nearSlabs, midW, nInner, lowWall.Thickness);
                                        EbSlab msO = GetSlabAt(nearSlabs, midW, nOuter, lowWall.Thickness);
                                        if (msI != null || msO != null)
                                        {
                                            EbSlab mS = msI ?? msO;
                                            string mK = Math.Round(midW.X, 0).ToString() + "_" + Math.Round(midW.Y, 0).ToString() + "_" + Math.Round(mS.Elevation, 0).ToString();
                                            if (!done.Contains(mK))
                                            {
                                                done.Add(mK);
                                                double mST = mS.Thickness, mEL = mS.Elevation;
                                                DbPt mI = new DbPt(midW.X + nInner.X * (lowWall.Thickness / 2.0), midW.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                                DbPt mO = new DbPt(midW.X + nOuter.X * (lowWall.Thickness / 2.0), midW.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                                View mTV = vMap[lowWall.UniqueId];
                                                affectedWalls.Add(lowWall.UniqueId);
                                                if (msI != null) { affectedSlabs.Add(msI.UniqueId); AddBottomLAndTopPad(mTV, mI, dirW, nOuter, nInner, mEL, mST, lW, leg, thick, boltD, edge, gE, gD, holeD); }
                                                if (msO != null) { affectedSlabs.Add(msO.UniqueId); AddBottomLAndTopPad(mTV, mO, dirW, nInner, nOuter, mEL, mST, lW, leg, thick, boltD, edge, gE, gD, holeD); }
                                                count++;
                                            }
                                        }
                                    }
                                    continue;
                                }
                                foreach (EbSlabPlate sp in spList)
                                {
                                    // Step9平钢板中心投影到墙方向，确定沿墙位置
                                    double spProj = (sp.ConPts[0].X - L1.X) * dirW.X + (sp.ConPts[0].Y - L1.Y) * dirW.Y;
                                    if (spProj < 50 || spProj > wLen - 50) continue;
                                    DbPt tpW = new DbPt(L1.X + dirW.X * spProj, L1.Y + dirW.Y * spProj, 0);
                                    EbSlab tsI = GetSlabAt(nearSlabs, tpW, nInner, lowWall.Thickness);
                                    EbSlab tsO = GetSlabAt(nearSlabs, tpW, nOuter, lowWall.Thickness);
                                    if (tsI == null && tsO == null) continue;
                                    EbSlab trS = tsI ?? tsO;
                                    string tK = Math.Round(tpW.X, 0).ToString() + "_" + Math.Round(tpW.Y, 0).ToString() + "_" + Math.Round(trS.Elevation, 0).ToString();
                                    if (done.Contains(tK)) continue; done.Add(tK);
                                    double tST = trS.Thickness, tEL = trS.Elevation;
                                    // L板拐角落在墙内表面（tpW + 墙厚/2偏移），2D不显示（Step9平钢板已显示）
                                    DbPt tpI = new DbPt(tpW.X + nInner.X * (lowWall.Thickness / 2.0), tpW.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                    DbPt tpO = new DbPt(tpW.X + nOuter.X * (lowWall.Thickness / 2.0), tpW.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                    View tTV = vMap[lowWall.UniqueId];
                                    affectedWalls.Add(lowWall.UniqueId);
                                    if (tsI != null) { affectedSlabs.Add(tsI.UniqueId); AddLowerLOnlySuppressed(tTV, tpI, dirW, nOuter, nInner, tEL, tST, lW, leg, thick, boltD, gE, gD, holeD); }
                                    if (tsO != null) { affectedSlabs.Add(tsO.UniqueId); AddLowerLOnlySuppressed(tTV, tpO, dirW, nInner, nOuter, tEL, tST, lW, leg, thick, boltD, gE, gD, holeD); }
                                    count++;
                                }
                            }
                            continue;
                        }

                        if (doorZones.Count == 0 || !isDoubleSided)
                        {
                            // ====================================================
                            // 无门洞 或 非双面楼板：保持原有间距算法
                            // ====================================================
                            List<double> offsets = new List<double>();
                            foreach (var seg in validSegs)
                            {
                                double segSt = seg.Item1;
                                double segEd = seg.Item2;
                                double segLen = segEd - segSt;
                                if (segLen < lW + leg) continue;

                                double cornerMargin = leg;
                                double leftEnd = (Math.Abs(segSt) < 1.0) ? minEnd + cornerMargin : minEnd;
                                double rightEnd = (Math.Abs(segEd - wLen) < 1.0) ? minEnd + cornerMargin : minEnd;

                                if (segLen <= leftEnd + rightEnd || segLen < 1500.0 || wLen < 1500.0)
                                {
                                    offsets.Add(segSt + segLen / 2.0);
                                }
                                else
                                {
                                    double availLen = segLen - leftEnd - rightEnd;
                                    int n = 1;
                                    if (availLen > 1500.0) n = (int)Math.Ceiling(availLen / 1500.0);
                                    double step = availLen / n;
                                    for (int k = 0; k <= n; k++)
                                        offsets.Add(segSt + leftEnd + k * step);
                                }
                            }

                            foreach (double off in offsets)
                            {
                                if (off < 50 || off > wLen - 50) continue;
                                DbPt pWallC = new DbPt(L1.X + dirW.X * off, L1.Y + dirW.Y * off, 0);

                                EbSlab slabInner = GetSlabAt(nearSlabs, pWallC, nInner, lowWall.Thickness);
                                EbSlab slabOuter = GetSlabAt(nearSlabs, pWallC, nOuter, lowWall.Thickness);

                                if (slabInner == null && slabOuter == null)
                                {
                                    if (upWall != null)
                                    {
                                        double noSlabElev = lowWall.TopBaseElev;
                                        DbPt noSlabInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                        DbPt noSlabOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                        View noSlabView = vMap[lowWall.UniqueId];
                                        affectedWalls.Add(lowWall.UniqueId); affectedWalls.Add(upWall.UniqueId);
                                        AddLongStraightPlate(noSlabView, noSlabInner, dirW, nOuter, noSlabElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                        AddLongStraightPlate(noSlabView, noSlabOuter, dirW, nInner, noSlabElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                        count++;
                                    }
                                    continue;
                                }

                                EbSlab refSlab = slabInner ?? slabOuter;
                                string key = Math.Round(pWallC.X, 0).ToString() + "_" + Math.Round(pWallC.Y, 0).ToString() + "_" + Math.Round(refSlab.Elevation, 0).ToString();
                                if (done.Contains(key)) continue; done.Add(key);

                                double sT = refSlab.Thickness;
                                double elev = refSlab.Elevation;
                                DbPt pInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                DbPt pOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                View targetV = vMap[lowWall.UniqueId];

                                affectedWalls.Add(lowWall.UniqueId);
                                if (upWall != null) affectedWalls.Add(upWall.UniqueId);
                                if (slabInner != null) affectedSlabs.Add(slabInner.UniqueId);
                                if (slabOuter != null) affectedSlabs.Add(slabOuter.UniqueId);

                                if (slabInner != null)
                                {
                                    if (upWall != null) AddL(targetV, pInner, dirW, nOuter, nInner, elev, sT, lW, leg, thick, boltD, gE, gD, holeD);
                                    else AddBottomLAndTopPad(targetV, pInner, dirW, nOuter, nInner, elev, sT, lW, leg, thick, boltD, edge, gE, gD, holeD);
                                }
                                else
                                {
                                    if (upWall != null) AddLongStraightPlate(targetV, pInner, dirW, nOuter, elev, sT, strW, strH, thick, boltD, edge, lW, leg);
                                    else AddVerticalPad(targetV, pInner, dirW, nOuter, elev, sT, lW, leg, thick, boltD, edge);
                                }

                                if (slabOuter != null)
                                {
                                    if (upWall != null) AddL(targetV, pOuter, dirW, nInner, nOuter, elev, sT, lW, leg, thick, boltD, gE, gD, holeD);
                                    else AddBottomLAndTopPad(targetV, pOuter, dirW, nInner, nOuter, elev, sT, lW, leg, thick, boltD, edge, gE, gD, holeD);
                                }
                                else
                                {
                                    if (upWall != null) AddLongStraightPlate(targetV, pOuter, dirW, nInner, elev, sT, strW, strH, thick, boltD, edge, lW, leg);
                                    else AddVerticalPad(targetV, pOuter, dirW, nInner, elev, sT, lW, leg, thick, boltD, edge);
                                }
                                count++;
                            }
                        }
                        else
                        {
                            // ====================================================
                            // 内墙+双面楼板+有门洞：墙肢中点十字对穿 + 门洞下侧L板
                            // ====================================================
                            foreach (var seg in validSegs)
                            {
                                double segSt = seg.Item1;
                                double segEd = seg.Item2;
                                double segLen = segEd - segSt;
                                if (segLen < lW + leg) continue;

                                double midOff = segSt + segLen / 2.0;
                                if (midOff < 50 || midOff > wLen - 50) continue;
                                // 墙肢中点与门洞边缘保持安全距离
                                bool tooCloseToDoor = false;
                                foreach (var dz in doorZones)
                                    if (Math.Abs(midOff - dz.Item1) < minEnd || Math.Abs(midOff - dz.Item2) < minEnd)
                                    { tooCloseToDoor = true; break; }
                                if (tooCloseToDoor) continue;
                                DbPt pWallC = new DbPt(L1.X + dirW.X * midOff, L1.Y + dirW.Y * midOff, 0);

                                EbSlab slabInner = GetSlabAt(nearSlabs, pWallC, nInner, lowWall.Thickness);
                                EbSlab slabOuter = GetSlabAt(nearSlabs, pWallC, nOuter, lowWall.Thickness);

                                // 内墙强制对称
                                if (slabInner == null && slabOuter != null) slabInner = slabOuter;
                                if (slabOuter == null && slabInner != null) slabOuter = slabInner;

                                if (slabInner == null && slabOuter == null)
                                {
                                    if (upWall != null)
                                    {
                                        double noSlabElev = lowWall.TopBaseElev;
                                        DbPt noSlabInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                        DbPt noSlabOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                        View noSlabView = vMap[lowWall.UniqueId];
                                        affectedWalls.Add(lowWall.UniqueId); affectedWalls.Add(upWall.UniqueId);
                                        AddLongStraightPlate(noSlabView, noSlabInner, dirW, nOuter, noSlabElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                        AddLongStraightPlate(noSlabView, noSlabOuter, dirW, nInner, noSlabElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                        count++;
                                    }
                                    continue;
                                }

                                EbSlab refSlab = slabInner ?? slabOuter;
                                string key = Math.Round(pWallC.X, 0).ToString() + "_" + Math.Round(pWallC.Y, 0).ToString() + "_" + Math.Round(refSlab.Elevation, 0).ToString();
                                if (done.Contains(key)) continue; done.Add(key);

                                double sT = refSlab.Thickness;
                                double elev = refSlab.Elevation;
                                DbPt pInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                DbPt pOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                View targetV = vMap[lowWall.UniqueId];

                                affectedWalls.Add(lowWall.UniqueId);
                                if (upWall != null) affectedWalls.Add(upWall.UniqueId);
                                if (slabInner != null) affectedSlabs.Add(slabInner.UniqueId);
                                if (slabOuter != null) affectedSlabs.Add(slabOuter.UniqueId);

                                if (slabInner != null)
                                {
                                    if (upWall != null) AddL(targetV, pInner, dirW, nOuter, nInner, elev, sT, lW, leg, thick, boltD, gE, gD, holeD);
                                    else AddBottomLAndTopPad(targetV, pInner, dirW, nOuter, nInner, elev, sT, lW, leg, thick, boltD, edge, gE, gD, holeD);
                                }
                                else
                                {
                                    if (upWall != null) AddLongStraightPlate(targetV, pInner, dirW, nOuter, elev, sT, strW, strH, thick, boltD, edge, lW, leg);
                                    else AddVerticalPad(targetV, pInner, dirW, nOuter, elev, sT, lW, leg, thick, boltD, edge);
                                }

                                if (slabOuter != null)
                                {
                                    if (upWall != null) AddL(targetV, pOuter, dirW, nInner, nOuter, elev, sT, lW, leg, thick, boltD, gE, gD, holeD);
                                    else AddBottomLAndTopPad(targetV, pOuter, dirW, nInner, nOuter, elev, sT, lW, leg, thick, boltD, edge, gE, gD, holeD);
                                }
                                else
                                {
                                    if (upWall != null) AddLongStraightPlate(targetV, pOuter, dirW, nInner, elev, sT, strW, strH, thick, boltD, edge, lW, leg);
                                    else AddVerticalPad(targetV, pOuter, dirW, nInner, elev, sT, lW, leg, thick, boltD, edge);
                                }
                                count++;
                            }

                            // --- 门洞区域：下侧L板（对齐Step9平钢板沿墙投影位置，L板拐角落在墙内表面）---
                            foreach (var dz in doorZones)
                            {
                                double doorSt = dz.Item1, doorEd = dz.Item2;
                                if (doorEd - doorSt < strW + 100.0) continue;
                                var doorPlates = FindSlabPlatesInRange(doorSt, doorEd, L1, dirW);
                                if (doorPlates.Count == 0)
                                {
                                    // 回退：门洞中点
                                    double midD = doorSt + (doorEd - doorSt) / 2.0;
                                    if (midD >= 50 && midD <= wLen - 50)
                                    {
                                        DbPt midW = new DbPt(L1.X + dirW.X * midD, L1.Y + dirW.Y * midD, 0);
                                        EbSlab dmI = GetSlabAt(nearSlabs, midW, nInner, lowWall.Thickness);
                                        EbSlab dmO = GetSlabAt(nearSlabs, midW, nOuter, lowWall.Thickness);
                                        if (dmI != null || dmO != null)
                                        {
                                            EbSlab dmS = dmI ?? dmO;
                                            string dmK = Math.Round(midW.X, 0).ToString() + "_" + Math.Round(midW.Y, 0).ToString() + "_" + Math.Round(dmS.Elevation, 0).ToString();
                                            if (!done.Contains(dmK))
                                            {
                                                done.Add(dmK);
                                                double dmST = dmS.Thickness, dmEL = dmS.Elevation;
                                                DbPt dmI2 = new DbPt(midW.X + nInner.X * (lowWall.Thickness / 2.0), midW.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                                DbPt dmO2 = new DbPt(midW.X + nOuter.X * (lowWall.Thickness / 2.0), midW.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                                View dmTV = vMap[lowWall.UniqueId];
                                                affectedWalls.Add(lowWall.UniqueId);
                                                if (upWall != null) affectedWalls.Add(upWall.UniqueId);
                                                if (dmI != null) { affectedSlabs.Add(dmI.UniqueId); AddLowerLOnlySuppressed(dmTV, dmI2, dirW, nOuter, nInner, dmEL, dmST, lW, leg, thick, boltD, gE, gD, holeD); }
                                                if (dmO != null) { affectedSlabs.Add(dmO.UniqueId); AddLowerLOnlySuppressed(dmTV, dmO2, dirW, nInner, nOuter, dmEL, dmST, lW, leg, thick, boltD, gE, gD, holeD); }
                                                count++;
                                            }
                                        }
                                    }
                                    continue;
                                }
                                foreach (EbSlabPlate sp in doorPlates)
                                {
                                    // 用Step9平钢板中心投影到墙方向，确定沿墙位置
                                    double spProj = (sp.ConPts[0].X - L1.X) * dirW.X + (sp.ConPts[0].Y - L1.Y) * dirW.Y;
                                    if (spProj < 50 || spProj > wLen - 50) continue;
                                    DbPt dpW = new DbPt(L1.X + dirW.X * spProj, L1.Y + dirW.Y * spProj, 0);
                                    EbSlab dsI = GetSlabAt(nearSlabs, dpW, nInner, lowWall.Thickness);
                                    EbSlab dsO = GetSlabAt(nearSlabs, dpW, nOuter, lowWall.Thickness);
                                    if (dsI == null && dsO == null) continue;
                                    EbSlab drS = dsI ?? dsO;
                                    string dK = Math.Round(dpW.X, 0).ToString() + "_" + Math.Round(dpW.Y, 0).ToString() + "_" + Math.Round(drS.Elevation, 0).ToString();
                                    if (done.Contains(dK)) continue; done.Add(dK);
                                    double dST = drS.Thickness, dEL = drS.Elevation;
                                    // L板拐角落在墙内表面：墙中线投影点 + 墙厚/2偏移到墙面，2D不显示（Step9平钢板已显示）
                                    DbPt dpI = new DbPt(dpW.X + nInner.X * (lowWall.Thickness / 2.0), dpW.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                    DbPt dpO = new DbPt(dpW.X + nOuter.X * (lowWall.Thickness / 2.0), dpW.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                    View dTV = vMap[lowWall.UniqueId];
                                    affectedWalls.Add(lowWall.UniqueId);
                                    if (upWall != null) affectedWalls.Add(upWall.UniqueId);
                                    if (dsI != null) affectedSlabs.Add(dsI.UniqueId);
                                    if (dsO != null) affectedSlabs.Add(dsO.UniqueId);
                                    if (dsI != null) AddLowerLOnlySuppressed(dTV, dpI, dirW, nOuter, nInner, dEL, dST, lW, leg, thick, boltD, gE, gD, holeD);
                                    if (dsO != null) AddLowerLOnlySuppressed(dTV, dpO, dirW, nInner, nOuter, dEL, dST, lW, leg, thick, boltD, gE, gD, holeD);
                                    count++;
                                }
                            }
                        }
                    }

                    EbWallPanel.FastRefreshMode = true;
                    EbSlab.FastRefreshMode = true;
                    foreach (var id in affectedWalls)
                    {
                        if (walls.TryGetValue(id, out var w))
                        {
                            w.Activate(); w.CalSolid(); w.EleCut();
                            w.ProLoaded();
                        }
                    }
                    foreach (var id in affectedSlabs)
                    {
                        if (slabs.TryGetValue(id, out var s))
                        {
                            s.Activate(); s.CalSolid();
                            s.ProLoaded();
                            try
                            {
                                var mModify = doc.GetType().GetMethod("ModifyElement");
                                if (mModify != null) mModify.Invoke(doc, new object[] { s });
                            }
                            catch { }
                        }
                    }
                    EbSlab.FastRefreshMode = false;
                    EbWallPanel.FastRefreshMode = false;

                    string warn = allSlabPlates.Count == 0 ? "\n⚠ 未检测到Step9平钢板，门洞/顶层位置将使用段中点对齐，请先运行Step9。" : "";
                    return $"✅ 极速布置完成！共生成 {count} 处合规节点。{warn}";
                }
                catch (Exception ex) { return $"❌ 排布引擎崩溃:\n{ex.Message}\n堆栈:\n{ex.StackTrace}"; }
                finally
                {
                    EbWallPanel.CommandTempCutters.Clear();
                    EbSlab.CommandTempCutters.Clear();
                }
            }

            private void AddL(View v, DbPt p, DbPt dW, DbPt nO, DbPt nI, double elev, double sT, double w, double l, double t, double b, double gE, double gD, double h)
            {
                EbVerticalLPlate up = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev), new DbPt(p.X + dW.X, p.Y + dW.Y, elev), new DbPt(p.X + nO.X, p.Y + nO.Y, elev), new DbPt(p.X, p.Y, elev - 1));
                up.IsInitializing = true;
                up.PlateWidth = w; up.WallLegLength = l; up.SlabLegLength = l; up.PlateThickness = t; up.BoltDiameter = b; up.GrooveExt = gE; up.GrooveDepth = gD; up.BoltHoleDepth = h;
                up.IsInitializing = false;
                up.Activate(); up.CalSolid();
                doc.AddElement(up, v);
                RegisterTempCutter(up);

                EbVerticalLPlate low = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nO.X, p.Y + nO.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1));
                low.IsInitializing = true;
                low.PlateWidth = w; low.WallLegLength = l; low.SlabLegLength = l; low.PlateThickness = t; low.BoltDiameter = b; low.GrooveExt = gE; low.GrooveDepth = gD; low.BoltHoleDepth = h;
                low.IsInitializing = false;
                low.Activate(); low.CalSolid();
                doc.AddElement(low, v);
                RegisterTempCutter(low);
            }

            // 门洞区域：只布下侧L板（Step9已在上方布平钢板）
            private void AddLowerLOnly(View v, DbPt p, DbPt dW, DbPt nO, DbPt nI, double elev, double sT, double w, double l, double t, double b, double gE, double gD, double h)
            {
                EbVerticalLPlate low = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nO.X, p.Y + nO.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1));
                low.IsInitializing = true;
                low.PlateWidth = w; low.WallLegLength = l; low.SlabLegLength = l; low.PlateThickness = t; low.BoltDiameter = b; low.GrooveExt = gE; low.GrooveDepth = gD; low.BoltHoleDepth = h;
                low.IsInitializing = false;
                low.Activate(); low.CalSolid();
                doc.AddElement(low, v);
                RegisterTempCutter(low);
            }

            // 顶层内墙/门洞对齐：下侧L板，2D不显示（Step9平钢板已负责2D）
            private void AddLowerLOnlySuppressed(View v, DbPt p, DbPt dW, DbPt nO, DbPt nI, double elev, double sT, double w, double l, double t, double b, double gE, double gD, double h)
            {
                EbVerticalLPlate low = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nO.X, p.Y + nO.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1));
                low.IsInitializing = true;
                low.PlateWidth = w; low.WallLegLength = l; low.SlabLegLength = l; low.PlateThickness = t; low.BoltDiameter = b; low.GrooveExt = gE; low.GrooveDepth = gD; low.BoltHoleDepth = h;
                low.Suppress2D = true;
                low.IsInitializing = false;
                low.Activate(); low.CalSolid();
                doc.AddElement(low, v);
                RegisterTempCutter(low);
            }

            private void AddBottomLAndTopPad(View v, DbPt p, DbPt dW, DbPt nIntoWall, DbPt nIntoRoom, double elev, double sT, double w, double l, double t, double b, double edge, double gE, double gD, double h)
            {
                EbVerticalLPlate lpB = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1));
                lpB.IsInitializing = true; lpB.PlateWidth = w; lpB.WallLegLength = l; lpB.SlabLegLength = l; lpB.PlateThickness = t; lpB.BoltDiameter = b; lpB.GrooveExt = gE; lpB.GrooveDepth = gD; lpB.BoltHoleDepth = h; lpB.IsInitializing = false;
                lpB.Activate(); lpB.CalSolid(); doc.AddElement(lpB, v); RegisterTempCutter(lpB);

                DbPt topPadCenter = new DbPt(p.X + nIntoRoom.X * (l / 2.0), p.Y + nIntoRoom.Y * (l / 2.0), elev);
                EbVerticalLPlate topPad = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev), new DbPt(p.X + dW.X, p.Y + dW.Y, elev), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, elev), new DbPt(p.X, p.Y, elev - 1));
                topPad.IsInitializing = true; topPad.IsFlatPad = true;
                topPad.PlateWidth = w; topPad.SlabLegLength = l; topPad.PlateThickness = t; topPad.BoltDiameter = b; topPad.GrooveExt = gE; topPad.GrooveDepth = gD; topPad.BoltHoleDepth = h;
                topPad.IsInitializing = false;
                topPad.Activate(); topPad.CalSolid(); doc.AddElement(topPad, v); RegisterTempCutter(topPad);
            }

            private void AddLongStraightPlate(View v, DbPt p, DbPt dW, DbPt nIntoWall, double elev, double sT, double strW, double strH, double thick, double boltD, double edge, double lW, double leg)
            {
                double totalH = 2 * strH + sT + 20.0;
                double outerCenterZ = elev - sT / 2.0;
                List<double> preciseZOffs = new List<double> { (elev + edge) - outerCenterZ, (elev + leg - edge) - outerCenterZ, (elev - sT - edge) - outerCenterZ, (elev - sT - leg + edge) - outerCenterZ };
                EbStraightPlate sp = new EbStraightPlate(new DbPt(p.X, p.Y, outerCenterZ), new DbPt(p.X + dW.X, p.Y + dW.Y, 0), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, 0))
                { PlateWidth = strW, PlateHeight = totalH, PlateThickness = thick, BoltDiameter = boltD, LeftBolt = strW / 2.0 - edge, RightBolt = strW / 2.0 - edge, CustomZOffsets = preciseZOffs };

                sp.Suppress2D = true;
                sp.Activate(); sp.CalSolid();
                doc.AddElement(sp, v); RegisterTempCutter(sp);
            }

            private void AddVerticalPad(View v, DbPt p, DbPt dW, DbPt nIntoWall, double elev, double sT, double w, double leg, double thick, double boltD, double edge)
            {
                EbStraightPlate spO = new EbStraightPlate(new DbPt(p.X, p.Y, elev - sT - leg / 2.0), new DbPt(p.X + dW.X, p.Y + dW.Y, 0), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, 0))
                { PlateWidth = w, PlateHeight = leg + 40, PlateThickness = thick, BoltDiameter = boltD, LeftBolt = w / 2.0 - edge, RightBolt = w / 2.0 - edge, CustomZOffsets = new List<double> { -(leg / 2.0 - edge), leg / 2.0 - edge } };

                spO.Suppress2D = true;
                spO.Activate(); spO.CalSolid();
                doc.AddElement(spO, v); RegisterTempCutter(spO);
            }

            // ===== 查找Step9平钢板在墙上的投影范围（去重，返回图元引用以保证2D精确对齐）=====
            private List<EbSlabPlate> FindSlabPlatesInRange(double rangeSt, double rangeEd, DbPt L1, DbPt dirW)
            {
                HashSet<string> seen = new HashSet<string>();
                List<Tuple<double, EbSlabPlate>> pairs = new List<Tuple<double, EbSlabPlate>>();

                void Scan(View v)
                {
                    if (v == null) return;
                    foreach (DbElement ele in doc.GetElements(v))
                    {
                        if (!(ele is EbSlabPlate sp) || sp.ConPts.Count < 3) continue;
                        if (!seen.Add(sp.UniqueId)) continue; // 跨视图去重
                        double proj = (sp.ConPts[0].X - L1.X) * dirW.X + (sp.ConPts[0].Y - L1.Y) * dirW.Y;
                        if (proj > rangeSt && proj < rangeEd)
                            pairs.Add(new Tuple<double, EbSlabPlate>(proj, sp));
                    }
                }

                Scan(doc.ActiveView2D);
                var floorViews = doc.GetViews(ViewFilter.FloorView);
                if (floorViews != null)
                    foreach (var fv in floorViews)
                        Scan(doc.GetViewByUniqueId(fv.UniqueId));

                pairs.Sort((a, b) => a.Item1.CompareTo(b.Item1));
                return pairs.Select(p => p.Item2).ToList();
            }

            // ==========================================
            // 🚀 核心探针算法：替换原有的模糊大圆检测，彻底阻断十字交接误判
            // ==========================================
            private EbSlab GetSlabAt(List<EbSlab> slabs, DbPt pWallC, DbPt nIntoRoom, double wallThick)
            {
                // 多根探针：从墙表面逐步深入房间，适应有凹槽和无凹槽两种墙体
                double[] testDists = { wallThick / 2.0 + 5.0, wallThick / 2.0 + 30.0, wallThick / 2.0 + 80.0, wallThick / 2.0 + 200.0 };

                foreach (var s in slabs)
                {
                    if (s.ConPts.Count < 4) continue;
                    List<DbPt> poly = s.ConPts.Take(4).ToList();

                    foreach (double dist in testDists)
                    {
                        DbPt testPt = new DbPt(pWallC.X + nIntoRoom.X * dist, pWallC.Y + nIntoRoom.Y * dist, 0);

                        // 必须从数学上严格验证探针的坐标落在楼板的多边形投影内部！
                        if (PointInPolygon(testPt, poly) > 0)
                        {
                            return s;
                        }
                    }
                }
                return null;
            }

            // 二维多边形射线求交法核心
            private int PointInPolygon(DbPt pt, List<DbPt> poly)
            {
                int intersectCount = 0;
                for (int i = 0; i < poly.Count; i++)
                {
                    DbPt p1 = poly[i]; DbPt p2 = poly[(i + 1) % poly.Count];

                    // 边缘容差判定
                    double l2 = Math.Pow(p1.X - p2.X, 2) + Math.Pow(p1.Y - p2.Y, 2);
                    double dist = 0;
                    if (l2 == 0) dist = Math.Sqrt(Math.Pow(pt.X - p1.X, 2) + Math.Pow(pt.Y - p1.Y, 2));
                    else
                    {
                        double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
                        DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);
                        dist = Math.Sqrt(Math.Pow(pt.X - proj.X, 2) + Math.Pow(pt.Y - proj.Y, 2));
                    }
                    if (dist < 5.0) return 2; // 正好在边界上，也算命中

                    // 射线穿透计数
                    if (((p1.Y > pt.Y) != (p2.Y > pt.Y)) && (pt.X < (p2.X - p1.X) * (pt.Y - p1.Y) / (p2.Y - p1.Y) + p1.X))
                    {
                        intersectCount++;
                    }
                }
                return (intersectCount % 2 == 1) ? 1 : 0; // 奇数次穿透证明点在内部
            }

            private DbPt GetDir(DbPt p1, DbPt p2)
            {
                double dx = p2.X - p1.X; double dy = p2.Y - p1.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                return len == 0 ? new DbPt(1, 0, 0) : new DbPt(dx / len, dy / len, 0);
            }

            private double DistanceToPolygon(DbPt pt, List<DbPt> poly)
            {
                double minDist = double.MaxValue;
                for (int i = 0; i < poly.Count; i++)
                {
                    DbPt p1 = poly[i]; DbPt p2 = poly[(i + 1) % poly.Count];
                    double l2 = Math.Pow(p1.X - p2.X, 2) + Math.Pow(p1.Y - p2.Y, 2);
                    if (l2 == 0) { minDist = Math.Min(minDist, Math.Sqrt(Math.Pow(pt.X - p1.X, 2) + Math.Pow(pt.Y - p1.Y, 2))); continue; }
                    double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
                    DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);
                    minDist = Math.Min(minDist, Math.Sqrt(Math.Pow(pt.X - proj.X, 2) + Math.Pow(pt.Y - proj.Y, 2)));
                }
                return minDist;
            }
        }
    }
}