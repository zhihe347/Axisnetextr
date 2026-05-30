using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Axisnetextr
{
    // ================================================================
    // OpenSEES 导出引擎（独立类，供多个命令共用）
    // ================================================================
    public class OpenSeesExporter
    {
        private Document doc;
        private Dictionary<string, int> nodeMap = new Dictionary<string, int>();
        private int nodeId = 1, matId = 1, secId = 1, eleId = 1;
        private List<string> tcl = new List<string>();
        private List<EbWallPanel> walls = new List<EbWallPanel>();
        private List<EbSlab> slabs = new List<EbSlab>();
        private List<EbVerticalLPlate> lPlates = new List<EbVerticalLPlate>();
        private List<EbSlabPlate> slabPlates = new List<EbSlabPlate>();
        private List<EbStraightPlate> straightPlates = new List<EbStraightPlate>();
        private Dictionary<ConcreteStrength, int> concMat = new Dictionary<ConcreteStrength, int>();
        private int steelMatTag = 0; // 钢筋 Steel02 材料标签
        private Dictionary<ConcreteStrength, int> concNDMat = new Dictionary<ConcreteStrength, int>(); // nDMaterial标签
        private Dictionary<string, int> secCache = new Dictionary<string, int>();
        private Dictionary<int, double> gravityLoads = new Dictionary<int, double>(); // 节点→累计自重(N)
        // 墙板→OpenSEES节点映射: wall.UniqueId → [nBotStart, nBotEnd, nTopEnd, nTopStart]
        public Dictionary<string, int[]> WallNodeMap = new Dictionary<string, int[]>();
        // 节点位移结果 (分析后填充)
        public Dictionary<int, double[]> NodeDisps = new Dictionary<int, double[]>();

        public double MaxWallHeight { get; private set; } // 最大墙高(mm)，ParseResults用
        public int NodeCount { get { return nodeId - 1; } }
        public int ElementCount { get { return eleId - 1; } }
        public int WallCount { get { return walls.Count; } }
        public int SlabCount { get { return slabs.Count; } }
        public int LPlateCount { get { return lPlates.Count; } }
        public int SlabPlateCount { get { return slabPlates.Count; } }
        public int BoltSpringCount = 0;

        public OpenSeesExporter(Document document) { doc = document; }

        public string Export(string outputPath = null)
        {
            if (string.IsNullOrEmpty(outputPath))
                outputPath = @"F:\EasyBIM\EasyBIM_Model.tcl";

            ScanElements();
            if (walls.Count == 0 && slabs.Count == 0) return "";

            tcl.Clear(); nodeMap.Clear(); concMat.Clear(); concNDMat.Clear(); secCache.Clear(); gravityLoads.Clear(); WallNodeMap.Clear();
            nodeId = 1; matId = 1; secId = 1; eleId = 1; BoltSpringCount = 0;

            Header();
            WriteModel();
            WriteMaterials();
            WriteNodes();
            WriteSections();
            WriteWalls();
            WriteSlabs();
            WriteSlabWallConnections();
            WriteSprings();
            WriteBoundaries();
            WriteLoads();
            WriteRecorders();
            WriteAnalysis();

            File.WriteAllLines(outputPath, tcl);
            return outputPath;
        }

        // ========== 扫描 ==========
        private void ScanElements()
        {
            walls.Clear(); slabs.Clear(); lPlates.Clear(); slabPlates.Clear(); straightPlates.Clear();
            var seenIds = new HashSet<string>();

            Action<View> scan = (v) => {
                if (v == null) return;
                foreach (DbElement ele in doc.GetElements(v))
                {
                    if (!seenIds.Add(ele.UniqueId)) continue; // 跨视图去重
                    if (ele is EbWallPanel wp && wp.ConPts.Count >= 2) walls.Add(wp);
                    if (ele.GetType().Name == "EbSlab" && ele is EbSlab sl && sl.ConPts.Count >= 4) slabs.Add(sl);
                    if (ele is EbVerticalLPlate lp && lp.ConPts.Count >= 4) lPlates.Add(lp);
                    if (ele is EbSlabPlate sp && sp.ConPts.Count >= 3) slabPlates.Add(sp);
                    if (ele is EbStraightPlate stp && stp.ConPts.Count >= 3) straightPlates.Add(stp);
                }
            };

            scan(doc.ActiveView2D);
            var views = doc.GetViews(ViewFilter.FloorView);
            if (views != null)
                foreach (var fv in views) scan(doc.GetViewByUniqueId(fv.UniqueId));
        }

        // ========== 文件头 ==========
        private void Header()
        {
            tcl.Add("# =================================================================");
            tcl.Add("# EasyBIM -> OpenSEES");
            tcl.Add("# " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            tcl.Add("# 墙板:" + walls.Count + " 楼板:" + slabs.Count);
            tcl.Add("# L板:" + lPlates.Count + " 平钢板:" + slabPlates.Count + " 直钢板:" + straightPlates.Count);
            tcl.Add("# 单位: N, mm, MPa");
            tcl.Add("# =================================================================");
            tcl.Add("");
        }

        // ========== 模型 ==========
        private void WriteModel()
        {
            tcl.Add("model BasicBuilder -ndm 3 -ndf 6;");
            tcl.Add("");
        }

        // ========== 材料 ==========
        private void WriteMaterials()
        {
            tcl.Add("# --- 材料 ---");
            var used = new HashSet<ConcreteStrength>();
            foreach (var w in walls) used.Add(w.MaterialStrength);
            foreach (var s in slabs) used.Add(s.MaterialStrength);
            if (used.Count == 0) used.Add(ConcreteStrength.C30);

            foreach (var cs in used)
            {
                double fc = -Fc(cs);
                int id = matId++;
                concMat[cs] = id;
                tcl.Add(string.Format("uniaxialMaterial Concrete01 {0}  {1:F1}  -0.002  {2:F1}  -0.0035;  # {3}",
                    id, fc, fc * 0.2, cs));

                // 对应的 nDMaterial (用于壳截面)
                int ndId = matId++;
                concNDMat[cs] = ndId;
                double E = Ec(cs);
                tcl.Add(string.Format("nDMaterial ElasticIsotropic {0}  {1:F0}  0.2  2.4e-9;  # {2} E={1:F0}MPa",
                    ndId, E, cs));
            }

            int steel = matId++;
            steelMatTag = steel;
            tcl.Add(string.Format("uniaxialMaterial Steel02 {0}  400.0  200000.0  0.01  18.5  0.925  0.15;  # HRB400", steel));

            int q235 = matId++;
            tcl.Add(string.Format("uniaxialMaterial Elastic {0}  206000.0;  # Q235", q235));
            tcl.Add("");
        }

        private double Fc(ConcreteStrength cs)
        {
            switch (cs)
            {
                case ConcreteStrength.C20: return 13.4;
                case ConcreteStrength.C30: return 20.1;
                case ConcreteStrength.C40: return 26.8;
                case ConcreteStrength.C50: return 32.4;
                case ConcreteStrength.C60: return 38.5;
                case ConcreteStrength.C70: return 44.5;
                default: return 20.1;
            }
        }

        private double Ec(ConcreteStrength cs) { return 4700.0 * Math.Sqrt(Fc(cs)); }

        // ========== 节点 ==========
        private int Node(double x, double y, double z)
        {
            string key = Math.Round(x, 1) + "_" + Math.Round(y, 1) + "_" + Math.Round(z, 1);
            if (!nodeMap.TryGetValue(key, out int id))
            {
                id = nodeId++;
                nodeMap[key] = id;
            }
            return id;
        }

        private int Node(DbPt pt) { return Node(pt.X, pt.Y, pt.Z); }

        private void WriteNodes()
        {
            tcl.Add("# --- 节点 ---");
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev, zT = wall.TopBaseElev;
                DbPt wS = wall.ConPts[0];
                DbPt wE = wall.ConPts[wall.ConPts.Count - 2];
                Node(wS.X, wS.Y, zB); Node(wE.X, wE.Y, zB);
                Node(wE.X, wE.Y, zT); Node(wS.X, wS.Y, zT);
            }
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                for (int i = 0; i < 4; i++) Node(slab.ConPts[i].X, slab.ConPts[i].Y, z);
            }
            // 板件节点不需要单独生成 — 弹簧直接连池中结构节点(墙/楼板角点)

            foreach (var kvp in nodeMap.OrderBy(k => k.Value))
            {
                string[] p = kvp.Key.Split('_');
                tcl.Add(string.Format("node {0}  {1}  {2}  {3};", kvp.Value, p[0], p[1], p[2]));
            }
            tcl.Add("");
        }

        // ========== 截面（素混凝土 LayeredShell，钢筋后续加回）==========
        private void WriteSections()
        {
            tcl.Add("# --- 截面 LayeredShell (素混凝土) ---");
            foreach (var wall in walls)
            {
                string key = (int)wall.Thickness + "_" + (int)wall.MaterialStrength;
                if (secCache.ContainsKey(key)) continue;
                int sid = secId++; secCache[key] = sid;

                double t = wall.Thickness;
                double t3 = t / 3.0;
                int ndMat = concNDMat.ContainsKey(wall.MaterialStrength) ? concNDMat[wall.MaterialStrength] : 1;
                tcl.Add(string.Format("section LayeredShell {0}  3  {1} {2:F1}  {1} {2:F1}  {1} {2:F1};  # 墙 t={3}mm {4}",
                    sid, ndMat, t3, (int)t, wall.MaterialStrength));
                tcl.Add("");
            }
        }

        // ========== 墙板（竖向壳，4节点沿墙中线：底1,底2,顶2,顶1）==========
        private void WriteWalls()
        {
            tcl.Add("# --- 墙板 ShellMITC4 (竖向) ---");
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev, zT = wall.TopBaseElev;
                DbPt wS = wall.ConPts[0];
                DbPt wE = wall.ConPts[wall.ConPts.Count - 2];
                double H = zT - zB;
                if (H < 10) continue;
                if (H > MaxWallHeight) MaxWallHeight = H;

                int n1 = Node(wS.X, wS.Y, zB); // 底-起点
                int n2 = Node(wE.X, wE.Y, zB); // 底-终点
                int n3 = Node(wE.X, wE.Y, zT); // 顶-终点
                int n4 = Node(wS.X, wS.Y, zT); // 顶-起点

                WallNodeMap[wall.UniqueId] = new[] { n1, n2, n3, n4 };

                string key = (int)wall.Thickness + "_" + (int)wall.MaterialStrength;
                secCache.TryGetValue(key, out int sid);
                if (sid == 0) sid = 1;

                int e = eleId++;
                tcl.Add(string.Format("element ShellMITC4 {0}  {1} {2} {3} {4}  {5};  # 墙 L={6} H={7} t={8}",
                    e, n1, n2, n3, n4, sid, (int)wall.WallLength, (int)H, (int)wall.Thickness));

                // 自重: t×L×H × ρg → 均分4节点
                double w = wall.Thickness * wall.WallLength * H * 2.354e-5;
                foreach (int n in new[] { n1, n2, n3, n4 })
                {
                    if (!gravityLoads.ContainsKey(n)) gravityLoads[n] = 0;
                    gravityLoads[n] += w / 4.0;
                }
            }
            tcl.Add("");
        }

        // ========== 楼板 (素混凝土3层，PlateRebar后续加回) ==========
        private void WriteSlabs()
        {
            tcl.Add("# --- 楼板 ShellMITC4 (素混凝土) ---");
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                int[] n = new int[4];
                for (int i = 0; i < 4; i++) n[i] = Node(slab.ConPts[i].X, slab.ConPts[i].Y, z);

                string key = (int)slab.Thickness + "_" + (int)slab.MaterialStrength;
                if (!secCache.TryGetValue(key, out int ss))
                {
                    ss = secId++; secCache[key] = ss;
                    double t = slab.Thickness;
                    double t3 = t / 3.0;
                    int ndMat = concNDMat.ContainsKey(slab.MaterialStrength) ? concNDMat[slab.MaterialStrength] : 1;
                    tcl.Add(string.Format("section LayeredShell {0}  3  {1} {2:F1}  {1} {2:F1}  {1} {2:F1};  # 楼板 t={3}mm {4}",
                        ss, ndMat, t3, (int)t, slab.MaterialStrength));
                }

                int e = eleId++;
                tcl.Add(string.Format("element ShellMITC4 {0}  {1} {2} {3} {4}  {5};  # 楼板 t={6}",
                    e, n[0], n[1], n[2], n[3], ss, (int)slab.Thickness));

                double area = PolygonArea(slab.ConPts);
                double w = area * slab.Thickness * 2.354e-5;
                for (int i = 0; i < 4; i++)
                {
                    if (!gravityLoads.ContainsKey(n[i])) gravityLoads[n[i]] = 0;
                    gravityLoads[n[i]] += w / 4.0;
                }
            }
            tcl.Add("");
        }

        private double PolygonArea(List<DbPt> pts)
        {
            double area = 0;
            for (int i = 0; i < pts.Count && i < 4; i++)
            {
                int j = (i + 1) % 4;
                area += pts[i].X * pts[j].Y - pts[j].X * pts[i].Y;
            }
            return Math.Abs(area) / 2.0;
        }

        // ========== 楼板-墙板 equalDOF 连接 ==========
        private void WriteSlabWallConnections()
        {
            tcl.Add("# --- 楼板-墙板 equalDOF ---");
            int connected = 0;
            var doneSlabNodes = new HashSet<int>(); // 防重复约束

            // 收集墙顶节点: (x, y, z) → nodeId
            var wallTopNodes = new List<Tuple<double, double, double, int>>();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zT = wall.TopBaseElev;
                DbPt wS = wall.ConPts[0];
                DbPt wE = wall.ConPts[wall.ConPts.Count - 2];
                // 墙顶两端节点
                int nS = Node(wS.X, wS.Y, zT);
                int nE = Node(wE.X, wE.Y, zT);
                wallTopNodes.Add(new Tuple<double, double, double, int>(wS.X, wS.Y, zT, nS));
                wallTopNodes.Add(new Tuple<double, double, double, int>(wE.X, wE.Y, zT, nE));
            }

            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                for (int i = 0; i < 4; i++)
                {
                    int slabN = Node(slab.ConPts[i].X, slab.ConPts[i].Y, z);
                    double sx = slab.ConPts[i].X, sy = slab.ConPts[i].Y;

                    // 找最近的墙顶节点 (同楼层Z, XY距离<800mm)
                    double bestDist = 800 * 800;
                    int bestWallNode = 0;
                    foreach (var wn in wallTopNodes)
                    {
                        if (Math.Abs(wn.Item3 - z) > 500) continue;
                        double dx = sx - wn.Item1, dy = sy - wn.Item2;
                        double d2 = dx * dx + dy * dy;
                        if (d2 < bestDist) { bestDist = d2; bestWallNode = wn.Item4; }
                    }
                    if (bestWallNode > 0 && doneSlabNodes.Add(slabN))
                    {
                        tcl.Add(string.Format("equalDOF {0} {1}  1 2 3;  # 楼板角→墙顶",
                            bestWallNode, slabN));
                        connected++;
                    }
                }
            }
            // 未连接的楼板节点：至少固定一个角XYZ，其余Z向约束
            int zFixed = 0;
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                var slabCornerNodes = new List<int>();
                for (int i = 0; i < 4; i++)
                    slabCornerNodes.Add(Node(slab.ConPts[i].X, slab.ConPts[i].Y, z));

                // 统计此楼板已被equalDOF连接的角数
                int connectedCorners = slabCornerNodes.Count(n => doneSlabNodes.Contains(n));
                bool hasFirstAnchor = false;

                for (int i = 0; i < 4; i++)
                {
                    int slabN = slabCornerNodes[i];
                    if (doneSlabNodes.Contains(slabN)) continue;

                    if (connectedCorners == 0 && !hasFirstAnchor)
                    {
                        // 完全悬空楼板的第1个角：固定XYZ防止刚体位移
                        tcl.Add(string.Format("fix {0}  1 1 1 0 0 0;  # 楼板角XYZ约束(防刚体)", slabN));
                        hasFirstAnchor = true;
                    }
                    else
                    {
                        tcl.Add(string.Format("fix {0}  0 0 1 0 0 0;  # 楼板角Z约束", slabN));
                    }
                    zFixed++;
                    doneSlabNodes.Add(slabN);
                }
            }
            tcl.Add(string.Format("# 楼板-墙板连接: {0}对, Z约束: {1}个", connected, zFixed));
            tcl.Add("");
        }

        // ================================================================
        // 螺栓连接节点本构模型（论文1：熊峰等，2025）
        // 四阶段骨架曲线：OA弹性→AB滑移→BC挤压强化→CD破坏
        // ================================================================

        // 材料常数
        private const double ES_STEEL = 206000.0;   // Q235钢板 E (MPa)
        private const double GS_STEEL = 79000.0;    // G = E/2(1+ν) ≈ 79000
        private const double FU_STEEL = 400.0;      // Q235 抗拉强度 (MPa)
        private const double FY_STEEL = 235.0;      // Q235 屈服强度 (MPa)
        private const double FSU_STEEL = 240.0;     // 0.6×fu 抗剪强度 (MPa)
        private const double FV_BOLT = 310.0;       // 10.9S M20 抗剪强度 (MPa)
        private const double MU1 = 0.35;            // 钢板-混凝土摩擦系数
        private const double PRELOAD_109S_M20 = 85000.0; // M20 10.9S 预紧力50% (N)
        private const double DELTA_BC = 2.5;        // BC段变形 (mm), 拟合值2-3mm
        private const double CONC_HOLE_D = 24.0;    // 混凝土螺栓孔直径 (mm)

        // 计算单个螺栓连接节点的受拉骨架曲线参数
        // 返回: [Fa, Δa, Δb, Fc, Δc, Fd, Δd] (N, mm)
        private double[] CalcTensileBackbone(double tp, double plateW, double boltDia,
            int nb, int np, double lp, double fc_conc, double ft_conc)
        {
            double Ap = tp * plateW;                // 钢板受拉截面面积 (mm²)
            double d = boltDia;
            double d1 = CONC_HOLE_D;
            double d2 = d + 4.0;                    // 钢板孔直径 (mm)

            // OA段: 弹性刚度
            double Fa = nb * MU1 * PRELOAD_109S_M20;
            double deltaA = Fa * lp / (np * ES_STEEL * Ap);

            // AB段: 滑移
            double deltaB = (d1 - d) + (d2 - d);

            // 各破坏模式承载力 (式5-9)
            double Np_cap = np * FY_STEEL * Ap;                     // 钢板受拉 (式5)
            double nv = 2.0;
            double Nvb = (nb / 2.0) * nv * (Math.PI * d * d / 4.0) * FV_BOLT; // 螺栓受剪 (式6)
            double Fl = 0.5 * ft_conc * 1.0 * (4 * 250) * (tp + 40) + 0.8 * 400 * 100 + 400 * 100; // 冲切简化 (式7)
            double k = 0.7;
            double Fsc = nb * MU1 * PRELOAD_109S_M20 + k * fc_conc * d * tp; // 孔壁承压 (式9)

            double Fc = Math.Min(Math.Min(Np_cap, Nvb), Math.Min(Fl, Fsc));  // 式10

            double deltaC = deltaB + DELTA_BC;
            double Fd = 0.9 * Fc;
            double deltaD = deltaC + 3.0 * DELTA_BC;

            return new double[] { Fa, deltaA, deltaB, Fc, deltaC, Fd, deltaD };
        }

        // 计算剪切骨架曲线 (式11-14)
        private double CalcShearCapacity(double tp, double plateW, double boltDia,
            int nb, int np, double lp, double ft_conc, double a, double b)
        {
            double d = boltDia;
            double d1 = CONC_HOLE_D;
            double ls = plateW;

            // 混凝土冲切 (式11)
            double Fl_shear = 0.5 * ft_conc * 1.0 * (4 * 250) * (tp + 40) + 0.8 * 400 * 100 + 400 * 100;
            double Vws = 2.0 * Fl_shear * b / a;

            // 钢板受弯 (式12)
            double Vpf = np * FU_STEEL * tp * ls * ls / (lp * lp);

            // 钢板受剪 (式13)
            double Vps = np * tp * lp * FSU_STEEL;

            return Math.Min(Math.Min(Vws, Vpf), Vps); // 式14
        }

        private void WriteSprings()
        {
            tcl.Add("# --- 螺栓连接节点弹簧 (论文1: 每板位双节点+zeroLength L=0) ---");

            // 收集墙/楼板元数据用于空间搜索
            var wallMeta = new List<Tuple<double, double, double, double, double, double, string>>();
            foreach (var w in walls)
            {
                if (w.ConPts.Count < 2) continue;
                DbPt s = w.ConPts[0], e = w.ConPts[w.ConPts.Count - 2];
                wallMeta.Add(new Tuple<double, double, double, double, double, double, string>(
                    s.X, s.Y, e.X, e.Y, w.BotBaseElev, w.TopBaseElev, w.UniqueId));
            }
            var slabMeta = new List<Tuple<double, double, double, double, double, string>>();
            foreach (var sl in slabs)
            {
                if (sl.ConPts.Count < 4) continue;
                slabMeta.Add(new Tuple<double, double, double, double, double, string>(
                    sl.ConPts[0].X, sl.ConPts[0].Y, sl.ConPts[2].X, sl.ConPts[2].Y, sl.Elevation, sl.UniqueId));
            }

            // 收集墙/楼板节点池 (标记类型: 0=墙, 1=楼板)
            var wallPool = new List<Tuple<double, double, double, int>>();
            var slabPool = new List<Tuple<double, double, double, int>>();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev, zT = wall.TopBaseElev;
                int nsB = Node(wall.ConPts[0].X, wall.ConPts[0].Y, zB);
                int neB = Node(wall.ConPts[wall.ConPts.Count - 2].X, wall.ConPts[wall.ConPts.Count - 2].Y, zB);
                wallPool.Add(new Tuple<double, double, double, int>(wall.ConPts[0].X, wall.ConPts[0].Y, zB, nsB));
                wallPool.Add(new Tuple<double, double, double, int>(wall.ConPts[wall.ConPts.Count - 2].X, wall.ConPts[wall.ConPts.Count - 2].Y, zB, neB));
                int nsT = Node(wall.ConPts[0].X, wall.ConPts[0].Y, zT);
                int neT = Node(wall.ConPts[wall.ConPts.Count - 2].X, wall.ConPts[wall.ConPts.Count - 2].Y, zT);
                wallPool.Add(new Tuple<double, double, double, int>(wall.ConPts[0].X, wall.ConPts[0].Y, zT, nsT));
                wallPool.Add(new Tuple<double, double, double, int>(wall.ConPts[wall.ConPts.Count - 2].X, wall.ConPts[wall.ConPts.Count - 2].Y, zT, neT));
            }
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                for (int i = 0; i < 4; i++)
                    slabPool.Add(new Tuple<double, double, double, int>(slab.ConPts[i].X, slab.ConPts[i].Y, z,
                        Node(slab.ConPts[i].X, slab.ConPts[i].Y, z)));
            }

            double fc = 20.1, ft = 1.78;
            if (walls.Count > 0) { fc = Fc(walls[0].MaterialStrength); ft = 0.1 * fc; }

            // 每板: 找最近的墙节点和楼板节点 → 直连 zeroLength (接受小距离L)
            foreach (var lp in lPlates)
            {
                if (lp.ConPts.Count < 4 || lp.Suppress2D) continue;
                double cx = lp.ConPts[0].X, cy = lp.ConPts[0].Y, cz = lp.ConPts[0].Z;
                int nW = NearestNode(cx, cy, cz, wallPool, 500.0);
                int nS = NearestNode(cx, cy, cz, slabPool, 500.0);
                if (nW == 0 || nS == 0 || nW == nS) continue;

                double tp = lp.PlateThickness, w = lp.PlateWidth, bd = lp.BoltDiameter;
                int nb = 8, np = 1; double lpDist = w - 2 * lp.EdgeDist;
                var bb = CalcTensileBackbone(tp, w, bd, nb, np, lpDist, fc, ft);
                double Fa = bb[0], Da = bb[1], Fc_ = bb[3], Dc_ = bb[4], Fd_ = bb[5], Dd_ = bb[6];
                double Vu = CalcShearCapacity(tp, w, bd, nb, np, lpDist, ft, 100, 140);
                double Kax = (Da > 0.001) ? Fa / Da : 2600000.0;
                double Ksh = Kax * 0.1;
                // 直接连墙-楼板节点对 (无新增节点, 无equalDOF)
                AddSpringDirect(nW, nS, Ksh, Kax);
                BoltSpringCount++;
            }

            foreach (var sp in slabPlates)
            {
                if (sp.ConPts.Count < 3) continue;
                double cx = sp.ConPts[0].X, cy = sp.ConPts[0].Y, cz = sp.ConPts[0].Z;
                int nW = NearestNode(cx, cy, cz, wallPool, 800.0);
                int nS = NearestNode(cx, cy, cz, slabPool, 800.0);
                if (nW == 0 || nS == 0 || nW == nS) continue;

                double tp = sp.PlateThickness, w = sp.BaseHeight, bd = sp.BoltDiameter;
                int nb = sp.BoltNumPerSide * 2, np = 2; double lpDist = sp.BaseWidth - 2 * sp.EdgeDist;
                var bb = CalcTensileBackbone(tp, w, bd, nb, np, lpDist, fc, ft);
                double Fa = bb[0], Da = bb[1], Fc_ = bb[3], Dc_ = bb[4], Fd_ = bb[5], Dd_ = bb[6];
                double Vu = CalcShearCapacity(tp, w, bd, nb, np, lpDist, ft, 100, 140);
                double Kax = (Da > 0.001) ? Fa / Da : 2600000.0;
                double Ksh = Kax * 0.1;
                AddSpringDirect(nW, nS, Ksh, Kax);
                BoltSpringCount++;
            }

            foreach (var stp in straightPlates)
            {
                if (stp.ConPts.Count < 3) continue;
                double cx = stp.ConPts[0].X, cy = stp.ConPts[0].Y, cz = stp.ConPts[0].Z;
                int nW1 = NearestNode(cx, cy, cz, wallPool, 800.0);
                int nW2 = NearestNodeExcluding(cx, cy, cz, wallPool, 800.0, nW1);
                if (nW1 == 0 || nW2 == 0 || nW1 == nW2) continue;

                double tp = stp.PlateThickness, w = stp.PlateHeight, bd = stp.BoltDiameter;
                int nb = 4, np = 2; double lpDist = 90;
                var bb = CalcTensileBackbone(tp, w, bd, nb, np, lpDist, fc, ft);
                double Fa = bb[0], Da = bb[1], Fc_ = bb[3], Dc_ = bb[4], Fd_ = bb[5], Dd_ = bb[6];
                double Vu = CalcShearCapacity(tp, w, bd, nb, np, lpDist, ft, 100, 140);
                double Kax = (Da > 0.001) ? Fa / Da : 2600000.0;
                double Ksh = Kax * 0.1;
                AddSpringDirect(nW1, nW2, Ksh, Kax);
                BoltSpringCount++;
            }

            tcl.Add(string.Format("# 等效弹簧总数: {0}", BoltSpringCount));
            tcl.Add("");
        }

        private int NearestNode(double cx, double cy, double cz,
            List<Tuple<double, double, double, int>> pool, double maxDist)
        {
            double best = maxDist * maxDist; int bestId = 0;
            foreach (var p in pool)
            {
                double dx = cx - p.Item1, dy = cy - p.Item2, dz = cz - p.Item3;
                double d3 = dx * dx + dy * dy + dz * dz;
                if (d3 < best) { best = d3; bestId = p.Item4; }
            }
            return bestId;
        }

        private int NearestNodeExcluding(double cx, double cy, double cz,
            List<Tuple<double, double, double, int>> pool, double maxDist, int excludeId)
        {
            double best = maxDist * maxDist; int bestId = 0;
            foreach (var p in pool)
            {
                if (p.Item4 == excludeId) continue;
                double dx = cx - p.Item1, dy = cy - p.Item2, dz = cz - p.Item3;
                double d3 = dx * dx + dy * dy + dz * dz;
                if (d3 < best) { best = d3; bestId = p.Item4; }
            }
            return bestId;
        }

        // 直连弹簧: 池节点对 + zeroLength, 不创建新节点
        private void AddSpringDirect(int nodeA, int nodeB, double Kshear, double Kaxial)
        {
            int ms = matId++;
            tcl.Add(string.Format("uniaxialMaterial Elastic {0}  {1:F0};  # Ks", ms, Kshear));
            int ma = matId++;
            tcl.Add(string.Format("uniaxialMaterial Elastic {0}  {1:F0};  # Ka", ma, Kaxial));
            int mr = matId++;
            tcl.Add(string.Format("uniaxialMaterial Elastic {0}  1.0e3;  # 转动柔性", mr));

            int ez = eleId++;
            tcl.Add(string.Format("element zeroLength {0}  {1} {2}  -mat {3} {3} {4} {5} {5} {5}  -dir 1 2 3 4 5 6;  # 螺栓弹簧",
                ez, nodeA, nodeB, ms, ma, mr));
        }

        // ================================================================
        // 抗侧刚度降低系数 (论文2: 熊峰等, 2022, 式19)
        // η = 0.05·ln(μ) + 0.29·ln(β) + (104α³+0.71)/(104α³+1) − 0.37·ξa
        // ================================================================
        private void WriteStiffnessReduction()
        {
            if (walls.Count == 0) return;

            tcl.Add("# --- 抗侧刚度降低系数 (论文2 式19) ---");
            double totalEta = 0; int wallCnt = 0;

            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double H = wall.TopBaseElev - wall.BotBaseElev;
                double b = wall.WallLength;
                double t = wall.Thickness;
                if (H < 10 || b < 10) continue;

                double beta = H / b;                         // 高宽比
                double As_steel = t * 190.0;                 // 近似钢板截面积
                double mu = As_steel / (b * t) * 100.0;      // 配钢率 (%)
                double alpha = 0.015;                        // 轴压比 (低多层≈0.015)
                double xi_a = 100.0 / b;                     // 节点相对位置 as/b

                double lnMu = mu > 0.001 ? Math.Log(mu) : 0;
                double lnBeta = Math.Log(beta);
                double alpha3 = alpha * alpha * alpha;
                double eta = 0.05 * lnMu + 0.29 * lnBeta
                    + (104.0 * alpha3 + 0.71) / (104.0 * alpha3 + 1.0)
                    - 0.37 * xi_a;

                if (eta > 1.0) eta = 1.0;
                if (eta < 0.1) eta = 0.1;
                totalEta += eta;
                wallCnt++;

                tcl.Add(string.Format("# 墙 L={0:F0} H={1:F0} t={2:F0} β={3:F2} μ={4:F2}% α={5:F3} ξa={6:F3} → η={7:F3}",
                    b, H, t, beta, mu, alpha, xi_a, eta));
            }

            if (wallCnt > 0)
            {
                double avgEta = totalEta / wallCnt;
                tcl.Add(string.Format("# 平均刚度降低系数 η_avg = {0:F3}  (共{1}片墙)", avgEta, wallCnt));
                tcl.Add(string.Format("# → 等效现浇刚度折减至 {0:F1}%", avgEta * 100));
            }
            tcl.Add("");
        }

        private DbPt Norm(DbPt p)
        {
            double l = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
            return l < 0.001 ? new DbPt(1, 0, 0) : new DbPt(p.X / l, p.Y / l, p.Z / l);
        }

        // ========== 边界 ==========
        private void WriteBoundaries()
        {
            tcl.Add("# --- 边界 ---");
            double zMin = double.MaxValue;
            foreach (var w in walls) zMin = Math.Min(zMin, w.BotBaseElev);
            if (slabs.Count > 0) foreach (var s in slabs) zMin = Math.Min(zMin, s.Elevation - s.Thickness);

            List<int> baseNodes = new List<int>();
            foreach (var kvp in nodeMap)
            {
                double z = double.Parse(kvp.Key.Split('_')[2]);
                if (Math.Abs(z - zMin) < 10.0) baseNodes.Add(kvp.Value);
            }
            foreach (int n in baseNodes) tcl.Add(string.Format("fix {0}  1 1 1 1 1 1;", n));
            tcl.Add(string.Format("recorder Node -file baseReaction.txt -node {0} -dof 1 2 3 reaction;",
                string.Join(" ", baseNodes)));
            tcl.Add(string.Format("# {0}个基底节点固结", baseNodes.Count));
            tcl.Add("");
        }

        // ========== 荷载（底部剪力法 GB 50011）==========
        private void WriteLoads()
        {
            tcl.Add("# --- 荷载 ---");
            tcl.Add("timeSeries Linear 1;");
            tcl.Add("");

            // 重力
            tcl.Add("# 重力荷载");
            tcl.Add("pattern Plain 1 1 {");
            foreach (var kvp in gravityLoads)
                if (kvp.Value > 0.1)
                    tcl.Add(string.Format("  load {0}  0.0  0.0  {1:F1}  0.0  0.0  0.0;", kvp.Key, -kvp.Value));
            tcl.Add("};");
            tcl.Add("");

            // === 底部剪力法计算水平地震力 ===
            // 1. 总重力荷载代表值 G_eq = 0.85 × 总自重
            double totalGravity = 0;
            foreach (var kvp in gravityLoads) totalGravity += kvp.Value;
            double G_eq = totalGravity * 0.85;

            // 2. 水平地震影响系数 α_max (按抗震等级)
            int seismicGrade = 3; // 默认三级
            foreach (var w in walls) { seismicGrade = w.SeismicGrade; break; }
            double alphaMax;
            switch (seismicGrade)
            {
                case 1: alphaMax = 0.32; break; // 9度
                case 2: alphaMax = 0.16; break; // 8度
                default: alphaMax = 0.08; break; // 7度(三级/四级)
            }

            double F_Ek = alphaMax * G_eq; // 底部总剪力 (N)

            // 3. 按楼层高度分配: F_i = F_Ek × (G_i × H_i) / Σ(G_j × H_j)
            var floorGravity = new Dictionary<double, double>(); // z → 自重
            var floorNodes = new Dictionary<double, List<int>>(); // z → 节点列表
            foreach (var kvp in nodeMap)
            {
                double z = double.Parse(kvp.Key.Split('_')[2]);
                double zKey = Math.Round(z / 500.0) * 500.0; // 500mm归并
                if (!floorNodes.ContainsKey(zKey)) { floorNodes[zKey] = new List<int>(); floorGravity[zKey] = 0; }
                floorNodes[zKey].Add(kvp.Value);
            }
            foreach (var kvp in gravityLoads)
            {
                if (!nodeMap.Values.Contains(kvp.Key)) continue;
                // 找节点Z
                foreach (var nkvp in nodeMap)
                    if (nkvp.Value == kvp.Key)
                    {
                        double z = double.Parse(nkvp.Key.Split('_')[2]);
                        double zKey = Math.Round(z / 500.0) * 500.0;
                        if (floorGravity.ContainsKey(zKey))
                            floorGravity[zKey] += kvp.Value;
                        break;
                    }
            }

            double zMin = floorGravity.Keys.Min();
            double sumGH = 0;
            foreach (var fg in floorGravity)
                sumGH += fg.Value * (fg.Key - zMin);

            // 4. 输出每层水平力
            int floorCnt = 0;
            double totalF = 0;
            tcl.Add(string.Format("# 地震力: F_Ek={0:F0}N α_max={1:F2} 抗震等级={2}",
                F_Ek, alphaMax, seismicGrade));
            tcl.Add("timeSeries Linear 2;");
            tcl.Add("pattern Plain 2 2 {");
            foreach (var fg in floorGravity.OrderBy(k => k.Key))
            {
                if (Math.Abs(fg.Key - zMin) < 100) continue; // 基底不加载
                double F_floor = sumGH > 0 ? F_Ek * fg.Value * (fg.Key - zMin) / sumGH : 0;
                if (F_floor < 100) continue;
                floorCnt++;

                if (floorNodes.TryGetValue(fg.Key, out var nlist) && nlist.Count > 0)
                {
                    double F_per_node = F_floor / nlist.Count;
                    foreach (int n in nlist)
                        tcl.Add(string.Format("  load {0}  {1:F1}  0.0  0.0  0.0  0.0  0.0;", n, F_per_node));
                    totalF += F_floor;
                }
            }
            tcl.Add("};");
            tcl.Add(string.Format("# 楼层数:{0} 总底部剪力:{1:F0}N ({2:F1}kN)", floorCnt, totalF, totalF / 1000.0));
            tcl.Add("");
        }

        // ========== 输出（必须在分析前定义）==========
        private void WriteRecorders()
        {
            tcl.Add("# --- 输出记录 ---");
            tcl.Add(string.Format("recorder Node -file displacement.txt -nodeRange 1 {0} -dof 1 2 3 disp;", nodeId - 1));
            tcl.Add("# 基底反力节点 (单独记录)");
            tcl.Add("");
        }

        // ========== 分析 ==========
        private void WriteAnalysis()
        {
            tcl.Add("# --- 分析设置 ---");
            tcl.Add("constraints Plain;");
            tcl.Add("numberer RCM;");
            tcl.Add("system UmfPack;");
            tcl.Add("test NormDispIncr 1.0e-6 30 0;");
            tcl.Add("algorithm Newton;");
            tcl.Add("integrator LoadControl 0.1;");
            tcl.Add("analysis Static;");
            tcl.Add("");
            tcl.Add("# --- 运行分析 (10步 = 全部荷载) ---");
            tcl.Add("set ok [analyze 10];");
            tcl.Add("if {$ok != 0} {");
            tcl.Add("  puts \"WARNING: 分析未收敛, 尝试ModifiedNewton...\";");
            tcl.Add("  test NormDispIncr 1.0e-4 100 0;");
            tcl.Add("  algorithm ModifiedNewton;");
            tcl.Add("  set ok [analyze 10];");
            tcl.Add("}");
            tcl.Add("");
            tcl.Add("puts \"分析完成。\";");
            tcl.Add("wipe;");
        }
    }

    // ================================================================
    // 命令 11: 仅导出 .tcl
    // ================================================================
    [CommandType("Complex", "11. 导出OpenSEES模型")]
    public class Cmd_11_OpenSeesExport : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            try
            {
                var exporter = new OpenSeesExporter(commandData.Document);
                string path = exporter.Export();
                if (string.IsNullOrEmpty(path))
                    commandData.UI.ShowMessageDialog("未找到墙板或楼板图元。");
                else
                    commandData.UI.ShowMessageDialog(string.Format(
                        "OpenSEES 模型已导出:\n{0}\n\n节点: {1}  单元: {2}\n墙板: {3}  楼板: {4}\nL板: {5}  平钢板: {6}",
                        path, exporter.NodeCount, exporter.ElementCount,
                        exporter.WallCount, exporter.SlabCount,
                        exporter.LPlateCount, exporter.SlabPlateCount));
            }
            catch (Exception ex) { commandData.UI.ShowMessageDialog("导出失败: " + ex.Message); }
            return Result.Succeeded;
        }
    }

    // ================================================================
    // 命令 12: 一键导出→求解→显示结果
    // ================================================================
    [CommandType("Complex", "12. 一键结构计算")]
    public class Cmd_12_StructuralAnalysis : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            try
            {
                // 1. 导出
                var exporter = new OpenSeesExporter(commandData.Document);
                string tclPath = exporter.Export();
                if (string.IsNullOrEmpty(tclPath))
                {
                    commandData.UI.ShowMessageDialog("未找到墙板或楼板图元。");
                    return Result.Succeeded;
                }

                // 2. 找 OpenSEES
                string exe = FindOpenSees();
                if (string.IsNullOrEmpty(exe))
                {
                    commandData.UI.ShowMessageDialog(
                        "模型已导出:\n" + tclPath + "\n\n" +
                        "但未找到 OpenSees.exe。\n" +
                        "请安装 OpenSEES (https://opensees.berkeley.edu)\n" +
                        "或将 OpenSees.exe 路径加入系统 PATH。\n\n" +
                        "常见路径: C:\\OpenSEES\\bin\\OpenSees.exe");
                    return Result.Succeeded;
                }

                // 3. 运行
                string workDir = Path.GetDirectoryName(tclPath);
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "\"" + tclPath + "\"",
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                var stdout = new System.Text.StringBuilder();
                var stderrFull = new System.Text.StringBuilder();
                using (var proc = new Process { StartInfo = psi })
                {
                    proc.OutputDataReceived += (s, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
                    proc.ErrorDataReceived += (s, e) => { if (e.Data != null) stderrFull.AppendLine(e.Data); };
                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    if (!proc.WaitForExit(60000))
                    {
                        proc.Kill();
                        commandData.UI.ShowMessageDialog("计算超时(60秒)，已终止。");
                        return Result.Succeeded;
                    }
                }
                string stdoutStr = stdout.ToString();
                string stderrStr = stderrFull.ToString();

                // 日志写入文件
                File.WriteAllText(Path.Combine(workDir, "opensees_log.txt"), stderrStr);

                // 过滤: 只保留 ERROR/WARNING/failed 行
                var stderrFiltered = new List<string>();
                foreach (var line in stderrStr.Split('\n'))
                {
                    string t = line.Trim();
                    if (t.StartsWith("ERROR") || t.StartsWith("WARNING") || t.Contains("failed")
                        || t.StartsWith("domain") || t.StartsWith("CTest") || t.StartsWith("StaticAnalysis"))
                        stderrFiltered.Add(t);
                }
                string stderrBrief = stderrFiltered.Count > 20
                    ? string.Join("\n", stderrFiltered.Take(10)) + "\n... (共" + stderrFiltered.Count + "行, 详见 opensees_log.txt)"
                    : string.Join("\n", stderrFiltered);

                // 4. 解析 + 工程判据
                string result = ParseResults(workDir, exporter);

                commandData.UI.ShowMessageDialog(
                    "=== 结构计算完成 ===\n\n" +
                    "求解器: " + Path.GetFileName(exe) + "\n" +
                    "模型: " + tclPath + "\n\n" +
                    "--- 计算结果 ---\n" + result + "\n" +
                    (stderrFiltered.Count > 0 ? "\n[求解日志: opensees_log.txt]" : ""));
            }
            catch (Exception ex) { commandData.UI.ShowMessageDialog("计算异常: " + ex.Message); }
            return Result.Succeeded;
        }

        private static string FindOpenSees()
        {
            string[] paths = {
                @"F:\opensees\tcleditor\bin\OpenSees.exe",
                @"F:\opensees\OpenSees.exe",
                @"F:\opensees\bin\OpenSees.exe",
                @"F:\OpenSees\OpenSees.exe",
                @"C:\OpenSEES\bin\OpenSees.exe",
                @"C:\OpenSees\bin\OpenSees.exe",
            };
            foreach (var p in paths) if (File.Exists(p)) return p;

            try
            {
                var psi = new ProcessStartInfo { FileName = "where", Arguments = "OpenSees.exe", UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var proc = Process.Start(psi))
                {
                    string r = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit(3000);
                    if (!string.IsNullOrEmpty(r)) return r.Split('\n')[0].Trim();
                }
            }
            catch { }
            return null;
        }

        private static string ParseResults(string dir, OpenSeesExporter exporter)
        {
            string dispFile = Path.Combine(dir, "displacement.txt");
            string reactFile = Path.Combine(dir, "baseReaction.txt");
            string s = "";
            exporter.NodeDisps.Clear();

            if (File.Exists(dispFile))
            {
                var allLines = File.ReadAllLines(dispFile);
                // 用最后一步的结果 (最后一行)
                if (allLines.Length > 0)
                {
                    var p = allLines[allLines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i + 2 < p.Length; i += 3)
                    {
                        int nodeId = i / 3 + 1;
                        if (double.TryParse(p[i], out double dx) && double.TryParse(p[i+1], out double dy))
                        {
                            double dz = double.TryParse(p[i+2], out double z) ? z : 0;
                            exporter.NodeDisps[nodeId] = new[] { dx, dy, dz };
                        }
                    }
                }

                // 按楼层分组统计
                var floorMaxDisp = new Dictionary<double, double>();
                var floorNodes = new Dictionary<double, int>();
                foreach (var kvp in exporter.WallNodeMap)
                {
                    int nTop1 = kvp.Value[2]; // 顶-终点
                    int nTop2 = kvp.Value[3]; // 顶-起点
                    if (exporter.NodeDisps.TryGetValue(nTop1, out double[] d1))
                    {
                        double d = Math.Sqrt(d1[0]*d1[0] + d1[1]*d1[1] + d1[2]*d1[2]);
                        // 估算标高从节点坐标
                        double z = 3000; // 近似
                        if (floorMaxDisp.ContainsKey(z)) floorMaxDisp[z] = Math.Max(floorMaxDisp[z], d);
                        else { floorMaxDisp[z] = d; floorNodes[z] = 0; }
                    }
                }

                // 全局最大
                double maxD = 0; int maxN = 0;
                foreach (var kvp in exporter.NodeDisps)
                {
                    double d = Math.Sqrt(kvp.Value[0]*kvp.Value[0] + kvp.Value[1]*kvp.Value[1] + kvp.Value[2]*kvp.Value[2]);
                    if (d > maxD) { maxD = d; maxN = kvp.Key; }
                }

                double H = exporter.MaxWallHeight > 100 ? exporter.MaxWallHeight : 3000;
                double drift = maxD / H;
                s += string.Format("最大顶点位移: {0:F2} mm\n", maxD);
                s += string.Format("层间位移角: 1/{0:F0}  (H={1:F0}mm)", maxD > 0.01 ? H / maxD : 0, H);
                if (drift > 1.0/1200) s += "  [超限! 弹性限值1/1200]";
                else if (drift > 1.0/2000) s += "  [接近限值]";
                else s += "  [满足]";
                s += "\n\n";
            }
            else s += "未找到位移文件。\n\n";

            if (File.Exists(reactFile))
            {
                double sumFx = 0, sumFy = 0, sumFz = 0;
                var allLines = File.ReadAllLines(reactFile);
                if (allLines.Length > 0)
                {
                    var p = allLines[allLines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i + 2 < p.Length; i += 3)
                    {
                        double.TryParse(p[i], out double fx);
                        double.TryParse(p[i+1], out double fy);
                        double.TryParse(p[i+2], out double fz);
                        sumFx += fx; sumFy += fy; sumFz += fz;
                    }
                }
                double baseShear = Math.Sqrt(sumFx * sumFx + sumFy * sumFy) / 1000.0;
                s += string.Format("基底反力: Fx={0:F1}kN Fy={1:F1}kN Fz={2:F1}kN\n", sumFx/1000, sumFy/1000, sumFz/1000);
                s += string.Format("基底剪力: {0:F1} kN\n\n", baseShear);
            }
            else s += "未找到反力文件。\n\n";

            // 总结
            s += "────────────────\n";
            s += string.Format("墙板: {0} 节点: {1} 单元: {2} 螺栓弹簧: {3}\n",
                exporter.WallCount, exporter.NodeCount, exporter.ElementCount, exporter.BoltSpringCount);

            return s;
        }

    }
}
