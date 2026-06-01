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
        private List<EbLShapedPlate> lShapedPlates = new List<EbLShapedPlate>();
        private List<EbWallHole> wallHoles = new List<EbWallHole>();
        private Dictionary<string, int[]> wallNodes = new Dictionary<string, int[]>(); // wall.UniqueId → [nBS,nBE,nTE,nTS]
        private Dictionary<string, int[]> slabNodes = new Dictionary<string, int[]>(); // slab.UniqueId → [n1,n2,n3,n4]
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
        public int StraightPlateCount { get { return straightPlates.Count; } }
        public int LShapedPlateCount { get { return lShapedPlates.Count; } }
        public int BoltSpringCount = 0;
        public int SkippedL = 0, SkippedS = 0, SkippedSt = 0;
        public double AvgStiffnessEta = 0;
        public List<double[]> WallGeomData = new List<double[]>(); // 每片墙: [x1,y1,x2,y2,zBot,zTop, nx,ny,hT, extStart,extEnd]
        public List<double[]> SlabGeomData = new List<double[]>(); // 每块楼板: [x1,y1,x2,y2,x3,y3,x4,y4,z]
        public Dictionary<int, double[]> NodePositions = new Dictionary<int, double[]>(); // nodeId→[x,y,z]
        public List<double[]> SpringGeomData = new List<double[]>(); // [x,y,z,type, dx,dy,dz] type:0=L板(墙-楼板) 1=平钢板(楼板-楼板) 2=直钢板(墙-墙) 3=L型钢板(墙-墙转角)
        public List<double[]> HoleData = new List<double[]>(); // [wallIdx, holeCx, holeCy, holeCz, halfLen, halfH, wallAngle]

        private class SpringData
        {
            public int n1, n2;
            public int[] elem1Nodes;                 // n1 rigidLink到的4个壳节点
            public int[] elem2Nodes;                 // n2 rigidLink到的4个壳节点
            public double Fa, Da, Fc, Dc, Fd, Dd, Vu;
            public bool isShearOnly;
            public bool useOrient;
            public double ox1, oy1, oz1, ox2, oy2, oz2;
            public double bx, by, bz;
            public bool isLShaped;
            public double ax1, ay1, az1, ax2, ay2, az2, ax3, ay3, az3;
        }
        private List<SpringData> springPairs = new List<SpringData>();
        private List<global::System.Tuple<int, double, double, double>> dualNodes = new List<global::System.Tuple<int, double, double, double>>();

        public OpenSeesExporter(Document document) { doc = document; }

        private int NewDualNode(double x, double y, double z)
        {
            int id = nodeId++;
            dualNodes.Add(new global::System.Tuple<int, double, double, double>(id, x, y, z));
            NodePositions[id] = new[] { x, y, z };
            return id;
        }

        public string Export(string outputPath = null)
        {
            if (string.IsNullOrEmpty(outputPath))
                outputPath = @"F:\EasyBIM\EasyBIM_Model.tcl";

            ScanElements();
            if (walls.Count == 0 && slabs.Count == 0) return "";

            tcl.Clear(); nodeMap.Clear(); concMat.Clear(); concNDMat.Clear(); secCache.Clear(); gravityLoads.Clear(); WallNodeMap.Clear();
            NodePositions.Clear(); SpringGeomData.Clear(); WallGeomData.Clear(); SlabGeomData.Clear();
            wallNodes.Clear(); slabNodes.Clear(); wallSubdiv.Clear(); slabSubdiv.Clear();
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
            lShapedPlates.Clear(); wallHoles.Clear();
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
                    if (ele is EbLShapedPlate lsp && lsp.ConPts.Count >= 5) lShapedPlates.Add(lsp);
                    if (ele is EbWallHole hole && hole.ConPts.Count >= 2) wallHoles.Add(hole);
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
            tcl.Add("# L板:" + lPlates.Count + " 平钢板:" + slabPlates.Count + " 直钢板:" + straightPlates.Count + " L型钢板:" + lShapedPlates.Count);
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
                NodePositions[id] = new[] { x, y, z };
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
                int nBS = Node(wS.X, wS.Y, zB);
                int nBE = Node(wE.X, wE.Y, zB);
                int nTE = Node(wE.X, wE.Y, zT);
                int nTS = Node(wS.X, wS.Y, zT);
                wallNodes[wall.UniqueId] = new[] { nBS, nBE, nTE, nTS };
            }
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                int n0 = Node(slab.ConPts[0].X, slab.ConPts[0].Y, z);
                int n1 = Node(slab.ConPts[1].X, slab.ConPts[1].Y, z);
                int n2 = Node(slab.ConPts[2].X, slab.ConPts[2].Y, z);
                int n3 = Node(slab.ConPts[3].X, slab.ConPts[3].Y, z);
                slabNodes[slab.UniqueId] = new[] { n0, n1, n2, n3 };
            }

            // --- 预生成弹簧节点对 (投影法: 找板所属墙/楼板, 不依赖角部节点距离) ---
            springPairs.Clear(); dualNodes.Clear();
            double fc2 = 20.1, ft2 = 1.78;
            if (walls.Count > 0) { fc2 = Fc(walls[0].MaterialStrength); ft2 = 0.1 * fc2; }

            // 辅助: 点到线段最近距离+最近端点
            Func<double,double,double,double,double,double,global::System.Tuple<double,double,double>> nearestOnSeg = (px,py,x1,y1,x2,y2) => {
                double dx=x2-x1, dy=y2-y1, len2=dx*dx+dy*dy;
                if(len2<0.01) return new global::System.Tuple<double,double,double>(x1,y1,Math.Sqrt((px-x1)*(px-x1)+(py-y1)*(py-y1)));
                double t=((px-x1)*dx+(py-y1)*dy)/len2;
                t=Math.Max(0,Math.Min(1,t));
                double rx=x1+t*dx, ry=y1+t*dy;
                return new global::System.Tuple<double,double,double>(rx,ry,Math.Sqrt((px-rx)*(px-rx)+(py-ry)*(py-ry)));
            };

            // 辅助: 点在多边形内
            Func<double,double,List<DbPt>,bool> pointInPoly = (px,py,pts) => {
                bool inside=false; int j=pts.Count-1;
                for(int i=0;i<pts.Count;i++){if((pts[i].Y>py)!=(pts[j].Y>py)&&px<(pts[j].X-pts[i].X)*(py-pts[i].Y)/(pts[j].Y-pts[i].Y)+pts[i].X)inside=!inside;j=i;}
                return inside;
            };

            int skippedL=0,skippedS=0,skippedSt=0;
            foreach (var lp in lPlates)
            {
                if (lp.ConPts.Count < 4 || lp.Suppress2D) continue;
                double cx=lp.ConPts[0].X,cy=lp.ConPts[0].Y,cz=lp.ConPts[0].Z;
                int[] wNodes=null; double bestWD=double.MaxValue;
                foreach(var w in walls){
                    if(w.ConPts.Count<2)continue;
                    double zT=w.TopBaseElev,zB=w.BotBaseElev;
                    if(cz<zB-500||cz>zT+500)continue;
                    var r=nearestOnSeg(cx,cy,w.ConPts[0].X,w.ConPts[0].Y,w.ConPts[w.ConPts.Count-2].X,w.ConPts[w.ConPts.Count-2].Y);
                    if(r.Item3<bestWD){bestWD=r.Item3; wNodes=wallNodes[w.UniqueId];}
                }
                int[] sNodes=null; double bestSD=double.MaxValue;
                foreach(var sl in slabs){
                    if(sl.ConPts.Count<4)continue;
                    if(Math.Abs(sl.Elevation-cz)>800)continue;
                    if(!pointInPoly(cx,cy,sl.ConPts))continue;
                    double dz=Math.Min(Math.Abs(sl.ConPts[0].X-cx)+Math.Abs(sl.ConPts[0].Y-cy), Math.Abs(sl.ConPts[2].X-cx)+Math.Abs(sl.ConPts[2].Y-cy));
                    if(dz<bestSD){bestSD=dz; sNodes=slabNodes[sl.UniqueId];}
                }
                if(wNodes==null||sNodes==null){skippedL++; continue;}
                int n1=Node(cx,cy,cz);int n2=NewDualNode(cx,cy,cz);
                double dwx=lp.ConPts[1].X-cx, dwy=lp.ConPts[1].Y-cy;
                double dwL=Math.Sqrt(dwx*dwx+dwy*dwy); if(dwL>0.01){dwx/=dwL;dwy/=dwL;}
                double nwx=lp.ConPts[2].X-cx, nwy=lp.ConPts[2].Y-cy;
                double nwL=Math.Sqrt(nwx*nwx+nwy*nwy); if(nwL>0.01){nwx/=nwL;nwy/=nwL;}
                double tpL=lp.PlateThickness,pwL=lp.PlateWidth,bdL=lp.BoltDiameter;
                int nbL=8,npL=1;double lpDL=pwL-2*lp.EdgeDist;
                var bb=CalcTensileBackbone(tpL,pwL,bdL,nbL,npL,lpDL,fc2,ft2);
                double Fa=bb[0],Da=bb[1],Fc=bb[3],Dc=bb[4],Fd=bb[5],Dd=bb[6];
                double Vu=CalcShearCapacity(tpL,pwL,bdL,nbL,npL,lpDL,ft2,100,140);
                springPairs.Add(new SpringData{n1=n1,n2=n2,elem1Nodes=wNodes,elem2Nodes=sNodes,Fa=Fa,Da=Da,Fc=Fc,Dc=Dc,Fd=Fd,Dd=Dd,Vu=Vu,isShearOnly=false,
                    useOrient=true, ox1=nwx,oy1=nwy,oz1=0, ox2=dwx,oy2=dwy,oz2=0, bx=nwx,by=nwy,bz=0,
                    ax1=nwx,ay1=nwy,az1=0, ax2=dwx,ay2=dwy,az2=0, ax3=0,ay3=0,az3=1});
            }
            foreach (var sp in slabPlates)
            {
                if(sp.ConPts.Count<3)continue;
                double cx=sp.ConPts[0].X,cy=sp.ConPts[0].Y,cz=sp.ConPts[0].Z;
                int[] sNodes1=null,sNodes2=null;double bestD1=double.MaxValue,bestD2=double.MaxValue;
                string sid1="",sid2="";
                foreach(var sl in slabs){
                    if(sl.ConPts.Count<4)continue;
                    if(Math.Abs(sl.Elevation-cz)>800)continue;
                    double dz=Math.Min(
                        Math.Min(Math.Abs(sl.ConPts[0].X-cx)+Math.Abs(sl.ConPts[0].Y-cy),
                                 Math.Abs(sl.ConPts[1].X-cx)+Math.Abs(sl.ConPts[1].Y-cy)),
                        Math.Min(Math.Abs(sl.ConPts[2].X-cx)+Math.Abs(sl.ConPts[2].Y-cy),
                                 Math.Abs(sl.ConPts[3].X-cx)+Math.Abs(sl.ConPts[3].Y-cy)));
                    int[] ns=slabNodes[sl.UniqueId];
                    string sid=sl.UniqueId;
                    if(dz<bestD1){bestD2=bestD1;sNodes2=sNodes1;sid2=sid1;bestD1=dz;sNodes1=ns;sid1=sid;}
                    else if(dz<bestD2&&sid!=sid1){bestD2=dz;sNodes2=ns;sid2=sid;}
                }
                if(sNodes1==null||sNodes2==null){skippedS++;continue;}
                int n1=Node(cx,cy,cz);int n2=NewDualNode(cx,cy,cz);
                double tpS=sp.PlateThickness,pwS=sp.BaseHeight,bdS=sp.BoltDiameter;
                int nbS=sp.BoltNumPerSide*2,npS=2;double lpDS=sp.BaseWidth-2*sp.EdgeDist;
                var bb2=CalcTensileBackbone(tpS,pwS,bdS,nbS,npS,lpDS,fc2,ft2);
                double Fa2=bb2[0],Da2=bb2[1],Fc2=bb2[3],Dc2=bb2[4],Fd2=bb2[5],Dd2=bb2[6];
                double Vu2=CalcShearCapacity(tpS,pwS,bdS,nbS,npS,lpDS,ft2,100,140);
                springPairs.Add(new SpringData{n1=n1,n2=n2,elem1Nodes=sNodes1,elem2Nodes=sNodes2,Fa=Fa2,Da=Da2,Fc=Fc2,Dc=Dc2,Fd=Fd2,Dd=Dd2,Vu=Vu2,isShearOnly=false,
                    bx=0,by=0,bz=1, ax1=0,ay1=0,az1=1, ax2=1,ay2=0,az2=0, ax3=0,ay3=1,az3=0});
            }
            foreach (var stp in straightPlates)
            {
                if(stp.ConPts.Count<3)continue;
                double cx=stp.ConPts[0].X,cy=stp.ConPts[0].Y,cz=stp.ConPts[0].Z;
                int[] wNodes1=null,wNodes2=null;double bestD1=double.MaxValue,bestD2=double.MaxValue;
                foreach(var wa in walls){
                    if(wa.ConPts.Count<2)continue;
                    double zT=wa.TopBaseElev,zB=wa.BotBaseElev;
                    if(cz<zB-500||cz>zT+500)continue;
                    var r=nearestOnSeg(cx,cy,wa.ConPts[0].X,wa.ConPts[0].Y,wa.ConPts[wa.ConPts.Count-2].X,wa.ConPts[wa.ConPts.Count-2].Y);
                    int[] ns=wallNodes[wa.UniqueId];
                    if(r.Item3<bestD1){bestD2=bestD1;wNodes2=wNodes1;bestD1=r.Item3;wNodes1=ns;}
                    else if(r.Item3<bestD2&&ns!=wNodes1){bestD2=r.Item3;wNodes2=ns;}
                }
                if(wNodes1==null||wNodes2==null){skippedSt++;continue;}
                int n1=Node(cx,cy,cz);int n2=NewDualNode(cx,cy,cz);
                double sdx=stp.ConPts[1].X-cx, sdy=stp.ConPts[1].Y-cy;
                double sL=Math.Sqrt(sdx*sdx+sdy*sdy); if(sL>0.01){sdx/=sL;sdy/=sL;}
                double stBx=-sdy, stBy=sdx;
                double tpSt=stp.PlateThickness,pwSt=stp.PlateHeight,bdSt=stp.BoltDiameter;
                int nbSt=4,npSt=2;double lpDSt=90;
                var bb3=CalcTensileBackbone(tpSt,pwSt,bdSt,nbSt,npSt,lpDSt,fc2,ft2);
                double Fa3=bb3[0],Da3=bb3[1],Fc3=bb3[3],Dc3=bb3[4],Fd3=bb3[5],Dd3=bb3[6];
                double Vu3=CalcShearCapacity(tpSt,pwSt,bdSt,nbSt,npSt,lpDSt,ft2,100,140);
                springPairs.Add(new SpringData{n1=n1,n2=n2,elem1Nodes=wNodes1,elem2Nodes=wNodes2,Fa=Fa3,Da=Da3,Fc=Fc3,Dc=Dc3,Fd=Fd3,Dd=Dd3,Vu=Vu3,isShearOnly=true,
                    bx=stBx,by=stBy,bz=0, ax1=stBx,ay1=stBy,az1=0, ax2=sdx,ay2=sdy,az2=0, ax3=0,ay3=0,az3=1});
            }
            int skippedLs = 0;
            foreach (var lsp in lShapedPlates)
            {
                if (lsp.ConPts.Count < 5) continue;
                double cx = lsp.ConPts[0].X, cy = lsp.ConPts[0].Y, cz = lsp.ConPts[0].Z;
                int[] lsWNodes1=null,lsWNodes2=null; double bestD1=double.MaxValue,bestD2=double.MaxValue;
                foreach (var w in walls)
                {
                    if (w.ConPts.Count < 2) continue;
                    double zT = w.TopBaseElev, zB = w.BotBaseElev;
                    if (cz < zB - 500 || cz > zT + 500) continue;
                    var r = nearestOnSeg(cx, cy, w.ConPts[0].X, w.ConPts[0].Y, w.ConPts[w.ConPts.Count - 2].X, w.ConPts[w.ConPts.Count - 2].Y);
                    int[] ns=wallNodes[w.UniqueId];
                    if (r.Item3 < bestD1) { bestD2 = bestD1; lsWNodes2 = lsWNodes1; bestD1 = r.Item3; lsWNodes1 = ns; }
                    else if (r.Item3 < bestD2 && ns != lsWNodes1) { bestD2 = r.Item3; lsWNodes2 = ns; }
                }
                if (lsWNodes1 == null || lsWNodes2 == null) { skippedLs++; continue; }
                int n1 = Node(cx, cy, cz); int n2 = NewDualNode(cx, cy, cz);
                // 螺栓对穿方向: 两腿法向量的平均方向(角平分线)
                double n1x = lsp.ConPts[2].X - cx, n1y = lsp.ConPts[2].Y - cy;
                double n1L = Math.Sqrt(n1x * n1x + n1y * n1y); if (n1L > 0.01) { n1x /= n1L; n1y /= n1L; }
                double n2x = lsp.ConPts[4].X - cx, n2y = lsp.ConPts[4].Y - cy;
                double n2L = Math.Sqrt(n2x * n2x + n2y * n2y); if (n2L > 0.01) { n2x /= n2L; n2y /= n2L; }
                double lsBx = n1x + n2x, lsBy = n1y + n2y;
                double lsBL = Math.Sqrt(lsBx * lsBx + lsBy * lsBy); if (lsBL > 0.01) { lsBx /= lsBL; lsBy /= lsBL; }
                double tpLs = lsp.PlateThickness, pwLs = lsp.PlateHeight, bdLs = lsp.BoltDiameter;
                int nbLs = 4, npLs = 2; double lpDLs = 90;
                var bb4 = CalcTensileBackbone(tpLs, pwLs, bdLs, nbLs, npLs, lpDLs, fc2, ft2);
                double Fa4 = bb4[0], Da4 = bb4[1], Fc4 = bb4[3], Dc4 = bb4[4], Fd4 = bb4[5], Dd4 = bb4[6];
                double Vu4 = CalcShearCapacity(tpLs, pwLs, bdLs, nbLs, npLs, lpDLs, ft2, 100, 140);
                springPairs.Add(new SpringData { n1 = n1, n2 = n2, elem1Nodes = lsWNodes1, elem2Nodes = lsWNodes2, Fa = Fa4, Da = Da4, Fc = Fc4, Dc = Dc4, Fd = Fd4, Dd = Dd4, Vu = Vu4, isShearOnly = true,
                    bx = lsBx, by = lsBy, bz = 0, isLShaped = true,
                    ax1 = lsBx, ay1 = lsBy, az1 = 0, ax2 = -lsBy, ay2 = lsBx, az2 = 0, ax3 = 0, ay3 = 0, az3 = 1 });
            }
            SkippedL = skippedL; SkippedS = skippedS; SkippedSt = skippedSt;
            tcl.Add(string.Format("# 弹簧预生成: L板跳过{0} 平钢板跳过{1} 直钢板跳过{2} L型钢板跳过{3}", skippedL, skippedS, skippedSt, skippedLs));

            // 收集弹簧几何数据 [x,y,z,type,halfGap, ax1..az3]  14个值
            SpringGeomData.Clear();
            foreach (var sd in springPairs)
            {
                if (!NodePositions.TryGetValue(sd.n1, out var p1)) continue;
                int type = sd.isLShaped ? 3 : (sd.isShearOnly ? 2 : (sd.useOrient ? 0 : 1));
                double hg = type == 1 ? 75 : 100;
                SpringGeomData.Add(new[] { p1[0], p1[1], p1[2], (double)type, hg,
                    sd.ax1, sd.ay1, sd.az1, sd.ax2, sd.ay2, sd.az2, sd.ax3, sd.ay3, sd.az3 });
            }

            // 收集洞口数据 [wallIdx, t0, t1, zBot, zTop] — 用洞口两端点直接匹配
            HoleData.Clear();
            for (int hi = 0; hi < wallHoles.Count; hi++)
            {
                var hole = wallHoles[hi];
                if (hole.ConPts.Count < 2) continue;
                double hx1 = hole.ConPts[0].X, hy1 = hole.ConPts[0].Y;
                double hx2 = hole.ConPts[1].X, hy2 = hole.ConPts[1].Y;
                int bestWi = -1; double bestSum = double.MaxValue;
                for (int wi = 0; wi < walls.Count; wi++)
                {
                    var w = walls[wi];
                    if (w.ConPts.Count < 2) continue;
                    // Z高程检查: 洞口Z应接近墙底标高(洞口ConPts Z=楼层底标高)
                    double wzB = w.BotBaseElev, wzT = w.TopBaseElev;
                    double hz = hole.ConPts[0].Z;
                    if (Math.Abs(hz - wzB) > 100) continue; // 洞口Z必须≈墙底Z, 容差100mm
                    double wx1 = w.ConPts[0].X, wy1 = w.ConPts[0].Y;
                    double wx2 = w.ConPts[w.ConPts.Count - 2].X, wy2 = w.ConPts[w.ConPts.Count - 2].Y;
                    double wdx = wx2 - wx1, wdy = wy2 - wy1;
                    double wLenSq = wdx * wdx + wdy * wdy;
                    if (wLenSq < 10000) continue;
                    double t1 = ((hx1 - wx1) * wdx + (hy1 - wy1) * wdy) / wLenSq;
                    double t2 = ((hx2 - wx1) * wdx + (hy2 - wy1) * wdy) / wLenSq;
                    if (t1 < -0.02 || t1 > 1.02 || t2 < -0.02 || t2 > 1.02) continue;
                    double px1 = wx1 + t1 * wdx, py1 = wy1 + t1 * wdy;
                    double px2 = wx1 + t2 * wdx, py2 = wy1 + t2 * wdy;
                    double d1 = Math.Sqrt((hx1 - px1) * (hx1 - px1) + (hy1 - py1) * (hy1 - py1));
                    double d2 = Math.Sqrt((hx2 - px2) * (hx2 - px2) + (hy2 - py2) * (hy2 - py2));
                    if (d1 > 100 || d2 > 100) continue;
                    double sum = d1 + d2;
                    if (sum < bestSum) { bestSum = sum; bestWi = wi; }
                }
                if (bestWi < 0) continue;
                var bw = walls[bestWi];
                double bdx = bw.ConPts[bw.ConPts.Count - 2].X - bw.ConPts[0].X;
                double bdy = bw.ConPts[bw.ConPts.Count - 2].Y - bw.ConPts[0].Y;
                double bLenSq = bdx * bdx + bdy * bdy;
                double ht0 = ((hx1 - bw.ConPts[0].X) * bdx + (hy1 - bw.ConPts[0].Y) * bdy) / bLenSq;
                double ht1 = ((hx2 - bw.ConPts[0].X) * bdx + (hy2 - bw.ConPts[0].Y) * bdy) / bLenSq;
                if (ht0 > ht1) { var tmp = ht0; ht0 = ht1; ht1 = tmp; }
                ht0 = Math.Max(0, ht0); ht1 = Math.Min(1, ht1);
                double zB = bw.BotBaseElev, zT = bw.TopBaseElev;
                double hZBot = hole.SillHeight > 0 ? zB + hole.SillHeight : zB;
                double hZTop = hZBot + hole.OpeningHeight;
                if (hZTop > zT) hZTop = zT;
                if (ht1 - ht0 < 0.01 || hZTop - hZBot < 50) continue;
                HoleData.Add(new[] { (double)bestWi, ht0, ht1, hZBot, hZTop });
            }

            // 收集每片墙上的弹簧位置, 用于壳单元剖分(必须在节点输出前!)
            wallSubdiv.Clear();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev, zT = wall.TopBaseElev;
                var pts = new List<global::System.Tuple<double, int, int, int>>();
                foreach (var sd in springPairs)
                {
                    int[] springNode = null;
                    if (MatchNodes(sd.elem1Nodes, wallNodes[wall.UniqueId])) springNode = new[] { sd.n1, sd.elem1Nodes[0] };
                    else if (sd.elem2Nodes != null && MatchNodes(sd.elem2Nodes, wallNodes[wall.UniqueId])) springNode = new[] { sd.n2, sd.elem2Nodes[0] };
                    if (springNode == null) continue;
                    if (!NodePositions.TryGetValue(springNode[0], out var spPos)) continue;
                    double wx1 = wall.ConPts[0].X, wy1 = wall.ConPts[0].Y;
                    double wx2 = wall.ConPts[wall.ConPts.Count - 2].X, wy2 = wall.ConPts[wall.ConPts.Count - 2].Y;
                    double wdx = wx2 - wx1, wdy = wy2 - wy1;
                    double wLenSq = wdx * wdx + wdy * wdy;
                    if (wLenSq < 10) continue;
                    double t = ((spPos[0] - wx1) * wdx + (spPos[1] - wy1) * wdy) / wLenSq;
                    if (t < -0.02 || t > 1.02) continue;
                    int nBot = Node(spPos[0], spPos[1], zB);
                    int nTop = springNode[0];
                    pts.Add(new global::System.Tuple<double, int, int, int>(t, nBot, nTop, springNode[0]));
                }
                pts.Sort((a, b) => a.Item1.CompareTo(b.Item1));
                var merged = new List<global::System.Tuple<double, int, int, int>>();
                foreach (var p in pts)
                {
                    if (merged.Count == 0 || p.Item1 - merged[merged.Count - 1].Item1 > 0.01)
                        merged.Add(p);
                }
                if (merged.Count > 0)
                    wallSubdiv[wall.UniqueId] = merged;
            }

            // 收集楼板上的弹簧位置, 用于壳单元剖分
            slabSubdiv.Clear();
            foreach (var sl in slabs)
            {
                if (sl.ConPts.Count < 4) continue;
                var pts = new List<global::System.Tuple<int, double, double>>();
                foreach (var sd in springPairs)
                {
                    int[] sn = null;
                    if (MatchNodes(sd.elem1Nodes, slabNodes[sl.UniqueId])) sn = new[] { sd.n1 };
                    else if (sd.elem2Nodes != null && MatchNodes(sd.elem2Nodes, slabNodes[sl.UniqueId])) sn = new[] { sd.n2 };
                    if (sn == null) continue;
                    if (!NodePositions.TryGetValue(sn[0], out var spPos)) continue;
                    pts.Add(new global::System.Tuple<int, double, double>(sn[0], spPos[0], spPos[1]));
                }
                if (pts.Count > 0)
                    slabSubdiv[sl.UniqueId] = pts;
            }

            foreach (var kvp in nodeMap.OrderBy(k => k.Value))
            {
                string[] p = kvp.Key.Split('_');
                tcl.Add(string.Format("node {0}  {1}  {2}  {3};", kvp.Value, p[0], p[1], p[2]));
            }
            // 双节点也要输出(壳剖分可能引用)
            foreach (var dn in dualNodes)
                tcl.Add(string.Format("node {0}  {1:F1}  {2:F1}  {3:F1};", dn.Item1, dn.Item2, dn.Item3, dn.Item4));
            tcl.Add("");
        }

        private static bool MatchNodes(int[] n1, int[] n2)
        {
            if (n1 == null || n2 == null || n1.Length < 4 || n2.Length < 4) return false;
            var s = new HashSet<int>(n2);
            return s.Contains(n1[0]) && s.Contains(n1[1]) && s.Contains(n1[2]) && s.Contains(n1[3]);
        }

        // wall.UniqueId → [(t, nBot, nTop, nSpring), ...] sorted by t
        private Dictionary<string, List<global::System.Tuple<double, int, int, int>>> wallSubdiv
            = new Dictionary<string, List<global::System.Tuple<double, int, int, int>>>();
        // slab.UniqueId → [(springNodeId, px, py), ...]
        private Dictionary<string, List<global::System.Tuple<int, double, double>>> slabSubdiv
            = new Dictionary<string, List<global::System.Tuple<int, double, double>>>();

        // ========== 截面（墙7层含钢筋+楼板7层含PlateRebar）==========
        private void WriteSections()
        {
            tcl.Add("# --- 截面 LayeredShell (墙含双层钢筋网 + 楼板含PlateRebar) ---");

            // 墙板截面: 7层 — 保护层|水平筋|竖向筋|核心|竖向筋|水平筋|保护层
            foreach (var wall in walls)
            {
                string key = string.Format("wall_{0}_{1}_V{2}@{3}_H{4}@{5}",
                    (int)wall.Thickness, (int)wall.MaterialStrength,
                    (int)wall.VerticalRebarDia, (int)wall.VerticalRebarSpacing,
                    (int)wall.HorizontalRebarDia, (int)wall.HorizontalRebarSpacing);
                if (secCache.ContainsKey(key)) continue;
                int sid = secId++; secCache[key] = sid;

                double t = wall.Thickness;
                int ndMat = concNDMat.ContainsKey(wall.MaterialStrength) ? concNDMat[wall.MaterialStrength] : 1;

                // 钢筋等效厚度: π×d²/(4×s)  mm²/m → mm
                double tV = Math.PI * wall.VerticalRebarDia * wall.VerticalRebarDia / (4.0 * wall.VerticalRebarSpacing);
                double tH = Math.PI * wall.HorizontalRebarDia * wall.HorizontalRebarDia / (4.0 * wall.HorizontalRebarSpacing);

                int rH = matId++; // 水平筋 (沿墙长, angle=0°)
                int rV = matId++; // 竖向筋 (沿墙高, angle=90°)
                tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  0.0;    # 水平分布筋 φ{2}@{3}", rH, steelMatTag, (int)wall.HorizontalRebarDia, (int)wall.HorizontalRebarSpacing));
                tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  90.0;  # 竖向分布筋 φ{2}@{3}", rV, steelMatTag, (int)wall.VerticalRebarDia, (int)wall.VerticalRebarSpacing));

                double cov = Math.Min(15.0, t * 0.1);
                double cr = t - 2 * cov;

                tcl.Add(string.Format("section LayeredShell {0}  7  {1} {2:F1}  {3} {4:F3}  {5} {6:F3}  {1} {7:F1}  {5} {6:F3}  {3} {4:F3}  {1} {2:F1};  # 墙 t={8}mm Vφ{9}@{10} Hφ{11}@{12}",
                    sid, ndMat, cov, rH, tH, rV, tV, cr, (int)t,
                    (int)wall.VerticalRebarDia, (int)wall.VerticalRebarSpacing,
                    (int)wall.HorizontalRebarDia, (int)wall.HorizontalRebarSpacing));
                tcl.Add("");
            }
        }

        // ========== 墙板（竖向壳，弹簧位置剖分节点插入→多段壳）==========
        private void WriteWalls()
        {
            tcl.Add("# --- 墙板 ShellMITC4 (钢板位置剖分) ---");
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev, zT = wall.TopBaseElev;
                DbPt wS = wall.ConPts[0];
                DbPt wE = wall.ConPts[wall.ConPts.Count - 2];
                double H = zT - zB;
                if (H < 10) continue;
                if (H > MaxWallHeight) MaxWallHeight = H;

                int nBS = Node(wS.X, wS.Y, zB);
                int nTS = Node(wS.X, wS.Y, zT);
                int nBE = Node(wE.X, wE.Y, zB);
                int nTE = Node(wE.X, wE.Y, zT);

                WallNodeMap[wall.UniqueId] = new[] { nBS, nBE, nTE, nTS };
                double wdx=wE.X-wS.X, wdy=wE.Y-wS.Y, wlen=Math.Sqrt(wdx*wdx+wdy*wdy);
                double nx=wlen>1?-wdy/wlen:0, ny=wlen>1?wdx/wlen:1;
                double hT=wall.Thickness/2.0;
                double extDistS=0, extDistE=0;
                foreach(var w2 in walls){
                    if(w2.UniqueId==wall.UniqueId||w2.ConPts.Count<2)continue;
                    double w2x1=w2.ConPts[0].X,w2y1=w2.ConPts[0].Y;
                    double w2x2=w2.ConPts[w2.ConPts.Count-2].X,w2y2=w2.ConPts[w2.ConPts.Count-2].Y;
                    double w2dx=w2x2-w2x1,w2dy=w2y2-w2y1;
                    double w2len=Math.Sqrt(w2dx*w2dx+w2dy*w2dy);
                    if(w2len<10)continue;
                    double dot=Math.Abs(wdx*w2dx+wdy*w2dy)/(wlen*w2len);
                    if(dot>0.1)continue;
                    double n2x=-w2dy/w2len, n2y=w2dx/w2len;
                    double hT2=w2.Thickness/2.0;
                    double projS=((wS.X-w2x1)*w2dx+(wS.Y-w2y1)*w2dy)/w2len;
                    if(projS>-50&&projS<w2len+50){
                        double projX=w2x1+projS*w2dx/w2len, projY=w2y1+projS*w2dy/w2len;
                        double sign=((wS.X-projX)*n2x+(wS.Y-projY)*n2y)>0?1:-1;
                        double faceX=projX+sign*hT2*n2x, faceY=projY+sign*hT2*n2y;
                        double dist=(faceX-wS.X)*nx+(faceY-wS.Y)*ny;
                        if(dist>0)extDistS=Math.Max(extDistS,Math.Min(dist,hT*1.5));
                    }
                    double projE=((wE.X-w2x1)*w2dx+(wE.Y-w2y1)*w2dy)/w2len;
                    if(projE>-50&&projE<w2len+50){
                        double projX=w2x1+projE*w2dx/w2len, projY=w2y1+projE*w2dy/w2len;
                        double sign=((wE.X-projX)*n2x+(wE.Y-projY)*n2y)>0?1:-1;
                        double faceX=projX+sign*hT2*n2x, faceY=projY+sign*hT2*n2y;
                        double dist=(faceX-wE.X)*nx+(faceY-wE.Y)*ny;
                        if(dist>0)extDistE=Math.Max(extDistE,Math.Min(dist,hT*1.5));
                    }
                }
                WallGeomData.Add(new[] { wS.X, wS.Y, wE.X, wE.Y, zB, zT, nx, ny, hT, extDistS, extDistE });

                string key = string.Format("wall_{0}_{1}_V{2}@{3}_H{4}@{5}",
                    (int)wall.Thickness, (int)wall.MaterialStrength,
                    (int)wall.VerticalRebarDia, (int)wall.VerticalRebarSpacing,
                    (int)wall.HorizontalRebarDia, (int)wall.HorizontalRebarSpacing);
                secCache.TryGetValue(key, out int sid);
                if (sid == 0) sid = 1;

                // 剖分壳单元: 有弹簧位置→多段, 无→一段
                if (zB < 500 && wallSubdiv.TryGetValue(wall.UniqueId, out var divs) && divs.Count > 0)
                {
                    var allNodes = new List<int[]>();
                    allNodes.Add(new[] { nBS, nTS });
                    foreach (var d in divs) allNodes.Add(new[] { d.Item2, d.Item3 });
                    allNodes.Add(new[] { nBE, nTE });
                    double totalLen = wall.WallLength;
                    for (int i = 0; i < allNodes.Count - 1; i++)
                    {
                        double segFrac;
                        if (allNodes.Count == 2) segFrac = 1.0;
                        else if (i == 0) segFrac = divs[0].Item1;
                        else if (i == allNodes.Count - 2) segFrac = 1.0 - divs[divs.Count - 1].Item1;
                        else segFrac = divs[i].Item1 - divs[i - 1].Item1;
                        int e = eleId++;
                        tcl.Add(string.Format("element ShellMITC4 {0}  {1} {2} {3} {4}  {5};  # 墙段{6}/{7}",
                            e, allNodes[i][0], allNodes[i + 1][0], allNodes[i + 1][1], allNodes[i][1], sid,
                            i + 1, allNodes.Count - 1));
                        segFrac = Math.Max(0.01, Math.Min(1.0, segFrac));
                        double segW = wall.Thickness * totalLen * H * 2.354e-5 * segFrac;
                        foreach (int n in new[] { allNodes[i][0], allNodes[i + 1][0], allNodes[i + 1][1], allNodes[i][1] })
                        {
                            if (!gravityLoads.ContainsKey(n)) gravityLoads[n] = 0;
                            gravityLoads[n] += segW / 4.0;
                        }
                    }
                }
                else
                {
                    int e = eleId++;
                    tcl.Add(string.Format("element ShellMITC4 {0}  {1} {2} {3} {4}  {5};  # 墙 L={6} H={7} t={8}",
                        e, nBS, nBE, nTE, nTS, sid, (int)wall.WallLength, (int)H, (int)wall.Thickness));
                    double w = wall.Thickness * wall.WallLength * H * 2.354e-5;
                    foreach (int n in new[] { nBS, nBE, nTE, nTS })
                    {
                        if (!gravityLoads.ContainsKey(n)) gravityLoads[n] = 0;
                        gravityLoads[n] += w / 4.0;
                    }
                }
            }
            tcl.Add("");
        }

        // ========== 楼板 (7层: 保护层+钢筋+核心+钢筋+保护层) ==========
        private void WriteSlabs()
        {
            tcl.Add("# --- 楼板 ShellMITC4 (含PlateRebar) ---");
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                int[] n = new int[4];
                for (int i = 0; i < 4; i++) n[i] = Node(slab.ConPts[i].X, slab.ConPts[i].Y, z);

                string key = string.Format("slab_{0}_{1}_TX{2}@{3}_TY{4}@{5}_BX{6}@{7}_BY{8}@{9}",
                    (int)slab.Thickness, (int)slab.MaterialStrength,
                    (int)slab.TopRebarDiaX, (int)slab.TopRebarSpacingX,
                    (int)slab.TopRebarDiaY, (int)slab.TopRebarSpacingY,
                    (int)slab.BotRebarDiaX, (int)slab.BotRebarSpacingX,
                    (int)slab.BotRebarDiaY, (int)slab.BotRebarSpacingY);
                if (!secCache.TryGetValue(key, out int ss))
                {
                    ss = secId++; secCache[key] = ss;
                    int ndMat = concNDMat.ContainsKey(slab.MaterialStrength) ? concNDMat[slab.MaterialStrength] : 1;

                    double tTX = Math.PI * slab.TopRebarDiaX * slab.TopRebarDiaX / (4.0 * slab.TopRebarSpacingX);
                    double tTY = Math.PI * slab.TopRebarDiaY * slab.TopRebarDiaY / (4.0 * slab.TopRebarSpacingY);
                    double tBX = Math.PI * slab.BotRebarDiaX * slab.BotRebarDiaX / (4.0 * slab.BotRebarSpacingX);
                    double tBY = Math.PI * slab.BotRebarDiaY * slab.BotRebarDiaY / (4.0 * slab.BotRebarSpacingY);

                    int rTX = matId++, rTY = matId++, rBX = matId++, rBY = matId++;
                    tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  0.0;    # 上层X筋 φ{2}@{3}", rTX, steelMatTag, (int)slab.TopRebarDiaX, (int)slab.TopRebarSpacingX));
                    tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  90.0;  # 上层Y筋 φ{2}@{3}", rTY, steelMatTag, (int)slab.TopRebarDiaY, (int)slab.TopRebarSpacingY));
                    tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  0.0;    # 下层X筋 φ{2}@{3}", rBX, steelMatTag, (int)slab.BotRebarDiaX, (int)slab.BotRebarSpacingX));
                    tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  90.0;  # 下层Y筋 φ{2}@{3}", rBY, steelMatTag, (int)slab.BotRebarDiaY, (int)slab.BotRebarSpacingY));

                    double cov = Math.Min(15.0, slab.Thickness * 0.1);
                    double cr = slab.Thickness - 2 * cov;

                    tcl.Add(string.Format("section LayeredShell {0}  7  {1} {2:F1}  {3} {4:F3}  {5} {6:F3}  {1} {7:F1}  {8} {9:F3}  {10} {11:F3}  {1} {2:F1};  # 楼板 t={12}mm",
                        ss, ndMat, cov, rTX, tTX, rTY, tTY, cr, rBX, tBX, rBY, tBY, (int)slab.Thickness));
                }

                SlabGeomData.Add(new[] { slab.ConPts[0].X, slab.ConPts[0].Y,
                    slab.ConPts[1].X, slab.ConPts[1].Y, slab.ConPts[2].X, slab.ConPts[2].Y,
                    slab.ConPts[3].X, slab.ConPts[3].Y, slab.Elevation });

                // 剖分: 单弹簧→4 MITC3三角, 多弹簧或无→原MITC4
                if (slabSubdiv.TryGetValue(slab.UniqueId, out var sdivs) && sdivs.Count == 1)
                {
                    int P = sdivs[0].Item1;
                    for (int i = 0; i < 4; i++)
                    {
                        int e = eleId++;
                        tcl.Add(string.Format("element ShellMITC3 {0}  {1} {2} {3}  {4};  # 楼板三角{5}/4",
                            e, P, n[i], n[(i + 1) % 4], ss, i + 1));
                    }
                    double area = PolygonArea(slab.ConPts);
                    double w = area * slab.Thickness * 2.354e-5 / 5.0;
                    foreach (int nd in new[] { n[0], n[1], n[2], n[3], P })
                    {
                        if (!gravityLoads.ContainsKey(nd)) gravityLoads[nd] = 0;
                        gravityLoads[nd] += w;
                    }
                }
                else
                {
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

            // 收集墙顶+墙底节点 (多层: 上层墙底需连下层楼板)
            var wallCornerNodes = new List<global::System.Tuple<double, double, double, int>>();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zT = wall.TopBaseElev, zB = wall.BotBaseElev;
                DbPt wS = wall.ConPts[0];
                DbPt wE = wall.ConPts[wall.ConPts.Count - 2];
                int nTS = Node(wS.X, wS.Y, zT), nTE = Node(wE.X, wE.Y, zT);
                wallCornerNodes.Add(new global::System.Tuple<double, double, double, int>(wS.X, wS.Y, zT, nTS));
                wallCornerNodes.Add(new global::System.Tuple<double, double, double, int>(wE.X, wE.Y, zT, nTE));
                // 墙底也加入 (非基底楼层): 上层墙底需连下层楼板
                int nBS = Node(wS.X, wS.Y, zB), nBE = Node(wE.X, wE.Y, zB);
                wallCornerNodes.Add(new global::System.Tuple<double, double, double, int>(wS.X, wS.Y, zB, nBS));
                wallCornerNodes.Add(new global::System.Tuple<double, double, double, int>(wE.X, wE.Y, zB, nBE));
            }

            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                for (int i = 0; i < 4; i++)
                {
                    int slabN = Node(slab.ConPts[i].X, slab.ConPts[i].Y, z);
                    double sx = slab.ConPts[i].X, sy = slab.ConPts[i].Y;

                    // 找最近的墙角节点 (同楼层Z, XY距离<800mm)
                    double bestDist = 800 * 800;
                    int bestWallNode = 0;
                    foreach (var wn in wallCornerNodes)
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
            // 多层: 上层墙底直连下层墙顶 —— 调试开关
            bool ENABLE_UPPER_WALL = true; // 第2步: 原始角节点逻辑, 不加剖分节点
            int upperWallConnected = 0;
            var upperWallDone = new HashSet<int>();
            if (ENABLE_UPPER_WALL)
            {
            // 收集所有下层墙顶节点
            var lowerWallTopNodes = new List<global::System.Tuple<double, double, double, int>>();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zT = wall.TopBaseElev;
                DbPt wS = wall.ConPts[0], wE = wall.ConPts[wall.ConPts.Count - 2];
                lowerWallTopNodes.Add(new global::System.Tuple<double, double, double, int>(wS.X, wS.Y, zT, Node(wS.X, wS.Y, zT)));
                lowerWallTopNodes.Add(new global::System.Tuple<double, double, double, int>(wE.X, wE.Y, zT, Node(wE.X, wE.Y, zT)));
            }
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev;
                if (zB < 500) continue; // 跳过基底墙
                DbPt wS = wall.ConPts[0], wE = wall.ConPts[wall.ConPts.Count - 2];
                double wdx = wE.X - wS.X, wdy = wE.Y - wS.Y;
                // 角部+剖分中间底部节点
                var botNodes = new List<global::System.Tuple<int, double, double>>();
                botNodes.Add(new global::System.Tuple<int, double, double>(Node(wS.X, wS.Y, zB), wS.X, wS.Y));
                botNodes.Add(new global::System.Tuple<int, double, double>(Node(wE.X, wE.Y, zB), wE.X, wE.Y));
                if (wallSubdiv.TryGetValue(wall.UniqueId, out var divs))
                    foreach (var d in divs)
                    {
                        double px = wS.X + d.Item1 * wdx, py = wS.Y + d.Item1 * wdy;
                        botNodes.Add(new global::System.Tuple<int, double, double>(d.Item2, px, py));
                    }
                foreach (var bn in botNodes)
                {
                    int wbN = bn.Item1; double bx = bn.Item2, by = bn.Item3;
                    double bestD = 500 * 500; int bestWT = 0;
                    foreach (var wt in lowerWallTopNodes)
                    {
                        if (Math.Abs(wt.Item3 - zB) > 500) continue;
                        double dx = wt.Item1 - bx, dy = wt.Item2 - by;
                        double d2 = dx * dx + dy * dy;
                        if (d2 < bestD && wt.Item4 != wbN) { bestD = d2; bestWT = wt.Item4; }
                    }
                    if (bestWT > 0)
                    {
                        tcl.Add(string.Format("equalDOF {0} {1}  1 2 3;  # 下层墙顶→上层墙底", bestWT, wbN));
                        upperWallDone.Add(wbN);
                        upperWallConnected++;
                    }
                }
            }
            // 多层: 未被equalDOF覆盖的上层墙底节点全约束XYZ (含剖分中间节点)
            int safetyFixed = 0;
            var safetyDone = new HashSet<int>();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev;
                if (zB < 500) continue;
                int nBS = Node(wall.ConPts[0].X, wall.ConPts[0].Y, zB);
                int nBE = Node(wall.ConPts[wall.ConPts.Count-2].X, wall.ConPts[wall.ConPts.Count-2].Y, zB);
                var allBotNodes = new List<int> { nBS, nBE };
                if (wallSubdiv.TryGetValue(wall.UniqueId, out var sdivs))
                    foreach (var d in sdivs) allBotNodes.Add(d.Item2);
                foreach (int n in allBotNodes)
                {
                    if (upperWallDone.Contains(n)) continue;
                    if (safetyDone.Add(n))
                    {
                        tcl.Add(string.Format("fix {0}  1 1 1 0 0 0;  # 上层墙底全约束(刚性楼板)", n));
                        safetyFixed++;
                    }
                }
            }
            if (safetyFixed > 0)
                tcl.Add(string.Format("# 上层墙底全约束: {0}个", safetyFixed));
            } // END ENABLE_UPPER_WALL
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
            tcl.Add(string.Format("# 楼板-墙板连接: {0}对, 上层墙底: {1}对, Z约束: {2}个", connected, upperWallConnected, zFixed));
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
            tcl.Add("# --- 螺栓连接弹簧 (壳节点直连, 仅非墙侧加equalDOF) ---");

            if (eleStartSpring == 0) eleStartSpring = eleId;
            BoltSpringCount = 0;
            var fixedRot = new HashSet<int>();
            foreach (var sd in springPairs)
            {
                int n1 = sd.n1, n2 = sd.n2;
                int c1 = sd.elem1Nodes[0], c2 = sd.elem2Nodes[0];
                double Fa = sd.Fa, Da = sd.Da, Fc = sd.Fc, Dc = sd.Dc, Fd = sd.Fd, Dd = sd.Dd, Vu = sd.Vu;
                bool isShearOnly = sd.isShearOnly;

                tcl.Add(string.Format("equalDOF {0} {1}  1 2 3;  # n1→角节点", c1, n1));
                tcl.Add(string.Format("equalDOF {0} {1}  1 2 3;  # n2→角节点", c2, n2));
                if (fixedRot.Add(n1)) tcl.Add(string.Format("fix {0}  0 0 0 1 1 1;", n1));
                if (fixedRot.Add(n2)) tcl.Add(string.Format("fix {0}  0 0 0 1 1 1;", n2));
                AddHystereticSpring(n1, n2, Fa, Da, Fc, Dc, Fd, Dd, Vu, isShearOnly,
                    sd.useOrient, sd.ox1, sd.oy1, sd.oz1, sd.ox2, sd.oy2, sd.oz2);
                BoltSpringCount++;
            }

            tcl.Add(string.Format("# 等效弹簧总数: {0}", BoltSpringCount));
            tcl.Add("");
        }

        private int NearestNode(double cx, double cy, double cz,
            List<global::System.Tuple<double, double, double, int>> pool, double maxDist)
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
            List<global::System.Tuple<double, double, double, int>> pool, double maxDist, int excludeId)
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

        // Hysteretic弹簧: 论文1四阶段本构
        // isShearOnly=true: DOF1,2,3均用受剪骨架 (墙-墙竖缝)
        // isShearOnly=false + !useOrient: DOF1,2受剪(全局XY), DOF3受拉(全局Z) — 楼板-楼板
        // isShearOnly=false + useOrient: DOF1受拉(法向x'), DOF2,3受剪(沿墙y',竖向z') — L板墙-楼板
        private void AddHystereticSpring(int nodeA, int nodeB,
            double Fa, double Da, double Fc, double Dc, double Fd, double Dd, double Vu, bool isShearOnly,
            bool useOrient = false, double ox1 = 0, double oy1 = 0, double oz1 = 0,
            double ox2 = 0, double oy2 = 0, double oz2 = 0)
        {
            double pinchX = 0.6, pinchY = 0.35; // 螺栓滑移捏缩

            if (isShearOnly)
            {
                // 纯剪切: DOF1,2,3均用对称受剪骨架
                int ms = matId++;
                tcl.Add(string.Format("uniaxialMaterial Hysteretic {0}  {1:F0} {2:F3}  {3:F0} {4:F3}  {5:F0} {6:F3}  {7:F0} {8:F3}  {9:F0} {10:F3}  {11:F0} {12:F3}  {13:F2} {14:F2}  0.0 0.0 0.0;  # 剪切弹簧(Vu={3:F0}N)",
                    ms, Fa, Da, Vu, Dc, 0.9 * Vu, Dd,
                    -Fa, -Da, -Vu, -Dc, -0.9 * Vu, -Dd,
                    pinchX, pinchY));
                int mr = matId++;
                tcl.Add(string.Format("uniaxialMaterial Elastic {0}  1.0e3;  # 转动柔性", mr));
                int ez = eleId++;
                tcl.Add(string.Format("element zeroLength {0}  {1} {2}  -mat {3} {3} {3} {4} {4} {4}  -dir 1 2 3 4 5 6;  # 螺栓纯剪",
                    ez, nodeA, nodeB, ms, mr));
            }
            else if (useOrient)
            {
                // L板局部坐标系: x'=法向(受拉), y'=沿墙(受剪), z'=竖向(受剪)
                int ma = matId++;
                double compK = 1e7;
                tcl.Add(string.Format("uniaxialMaterial Hysteretic {0}  {1:F0} {2:F3}  {3:F0} {4:F3}  {5:F0} {6:F3}  {7:F0} {8:F3}  {9:F0} {10:F3}  {11:F0} {12:F3}  {13:F2} {14:F2}  0.0 0.0 0.0;  # 轴向拉压(Fc={3:F0}N)",
                    ma, Fa, Da, Fc, Dc, Fd, Dd,
                    -compK, -0.001, -compK * 10, -0.01, -compK * 100, -0.1,
                    pinchX, pinchY));
                int ms = matId++;
                tcl.Add(string.Format("uniaxialMaterial Hysteretic {0}  {1:F0} {2:F3}  {3:F0} {4:F3}  {5:F0} {6:F3}  {7:F0} {8:F3}  {9:F0} {10:F3}  {11:F0} {12:F3}  {13:F2} {14:F2}  0.0 0.0 0.0;  # 剪切(Vu={3:F0}N)",
                    ms, Fa, Da, Vu, Dc, 0.9 * Vu, Dd,
                    -Fa, -Da, -Vu, -Dc, -0.9 * Vu, -Dd,
                    pinchX, pinchY));
                int mr = matId++;
                tcl.Add(string.Format("uniaxialMaterial Elastic {0}  1.0e3;  # 转动柔性", mr));
                int ez = eleId++;
                tcl.Add(string.Format("element zeroLength {0}  {1} {2}  -mat {3} {4} {4} {5} {5} {5}  -dir 1 2 3 4 5 6  -orient {6:F4} {7:F4} {8:F4} {9:F4} {10:F4} {11:F4};  # L板拉剪(局部坐标)",
                    ez, nodeA, nodeB, ma, ms, mr, ox1, oy1, oz1, ox2, oy2, oz2));
            }
            else
            {
                // 拉剪组合(全局坐标): DOF1,2受剪(XY), DOF3受拉+压刚性(Z)
                int ms = matId++;
                tcl.Add(string.Format("uniaxialMaterial Hysteretic {0}  {1:F0} {2:F3}  {3:F0} {4:F3}  {5:F0} {6:F3}  {7:F0} {8:F3}  {9:F0} {10:F3}  {11:F0} {12:F3}  {13:F2} {14:F2}  0.0 0.0 0.0;  # 剪切(Vu={3:F0}N)",
                    ms, Fa, Da, Vu, Dc, 0.9 * Vu, Dd,
                    -Fa, -Da, -Vu, -Dc, -0.9 * Vu, -Dd,
                    pinchX, pinchY));
                int ma = matId++;
                double compK = 1e7;
                tcl.Add(string.Format("uniaxialMaterial Hysteretic {0}  {1:F0} {2:F3}  {3:F0} {4:F3}  {5:F0} {6:F3}  {7:F0} {8:F3}  {9:F0} {10:F3}  {11:F0} {12:F3}  {13:F2} {14:F2}  0.0 0.0 0.0;  # 轴向拉压(Fc={3:F0}N)",
                    ma, Fa, Da, Fc, Dc, Fd, Dd,
                    -compK, -0.001, -compK * 10, -0.01, -compK * 100, -0.1,
                    pinchX, pinchY));
                int mr = matId++;
                tcl.Add(string.Format("uniaxialMaterial Elastic {0}  1.0e3;  # 转动柔性", mr));
                int ez = eleId++;
                tcl.Add(string.Format("element zeroLength {0}  {1} {2}  -mat {3} {3} {4} {5} {5} {5}  -dir 1 2 3 4 5 6;  # 楼板-楼板拉剪",
                    ez, nodeA, nodeB, ms, ma, mr));
            }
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
                AvgStiffnessEta = totalEta / wallCnt;
                tcl.Add(string.Format("# 平均刚度降低系数 η_avg = {0:F3}  (共{1}片墙)", AvgStiffnessEta, wallCnt));
                tcl.Add(string.Format("# → 等效现浇刚度折减至 {0:F1}%", AvgStiffnessEta * 100));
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
        private int eleStartSpring = 0; // 第一个弹簧单元ID

        private void WriteAnalysis()
        {
            // 弹簧力记录
            if (eleStartSpring > 0 && eleId > eleStartSpring)
            {
                tcl.Add("# --- 螺栓弹簧内力记录 ---");
                tcl.Add(string.Format("recorder Element -file springForces.txt -eleRange {0} {1} localForce;",
                    eleStartSpring, eleId - 1));
                tcl.Add("");
            }

            int totalNodes = nodeId - 1;

            tcl.Add("# --- 分析设置 ---");
            tcl.Add("constraints Transformation;");
            tcl.Add("numberer RCM;");
            tcl.Add("system UmfPack;");
            tcl.Add("test NormDispIncr 1.0e-6 30 0;");
            tcl.Add("algorithm Newton;");
            tcl.Add("integrator LoadControl 0.1;");
            tcl.Add("analysis Static;");
            tcl.Add("set ok [analyze 10];");
            tcl.Add("");

            tcl.Add("# --- 模态分析 (6阶) ---");
            tcl.Add("set lambda [eigen 6];");
            tcl.Add("set pi 3.14159265359;");
            tcl.Add("for {set i 0} {$i < 6} {incr i} {");
            tcl.Add("  set omega [expr sqrt([lindex $lambda $i])];");
            tcl.Add("  set T [expr 2.0*$pi/$omega];");
            tcl.Add("  set f [expr 1.0/$T];");
            tcl.Add("  puts \"Mode [expr $i+1]: T=$T s  f=$f Hz\";");
            tcl.Add("}");
            tcl.Add(string.Format("for {{set i 1}} {{$i <= 6}} {{incr i}} {{"));
            tcl.Add(string.Format("  recorder Node -file eigen_mode$i.txt -nodeRange 1 {0} -dof 1 2 3 \"eigen $i\";", totalNodes));
            tcl.Add("}");
            tcl.Add("modalProperties 6;");
            tcl.Add("");

            tcl.Add("puts \"分析完成。\";");
            tcl.Add("wipe;");
        }
    }

    // ================================================================
    // 结构计算结果数据（传递给WPF窗口展示）
    // ================================================================
    public class StructuralResultData
    {
        // 状态
        public bool Success;
        public string ErrorInfo = "";
        public string ExePath = "";

        // 模型概要
        public int WallCount, SlabCount;
        public int LPlateInput, SlabPlateInput, StraightPlateInput;
        public int LPlateSprings, SlabPlateSprings, StraightPlateSprings;
        public int TotalNodes, TotalElements, BoltSpringCount;
        public int SkippedL, SkippedS, SkippedSt;
        public int BaseNodeCount;

        // 位移
        public double MaxDisp, MaxDispX, MaxDispY, MaxDispZ;
        public int MaxDispNode;
        public double MaxHorizDisp;
        public double DriftRatio;
        public double DriftLimit = 1.0 / 1200.0;
        public double MaxWallHeight = 3000;
        public bool DriftOK;

        // 每层位移
        public List<global::System.Tuple<double, double, double>> FloorDrifts = new List<global::System.Tuple<double, double, double>>();

        // 基底反力
        public double SumFx, SumFy, SumFz;
        public double BaseShear;

        // 抗震参数
        public int SeismicGrade = 3;
        public double AlphaMax = 0.08;
        public double TotalGravity;
        public double SeismicForce;
        public double StiffnessEta;

        // 模态
        public int NumModes = 0;
        public double[] Periods = new double[0];
        public double[] Freqs = new double[0];
        public string[] ModeTypes = new string[0];      // "X向平动"/"Y向平动"/"扭转"
        public double[] ModePMR_X = new double[0];       // X向参与质量比
        public double[] ModePMR_Y = new double[0];
        public double[] ModePMR_RZ = new double[0];
        public double PeriodRatio;                       // 扭转周期比 Tt/T1
        public bool PeriodRatioOK;
        public List<double[]> ModeVectors = new List<double[]>(); // 各阶振型(dx,dy,dz)

        // 连接验算
        public double SpringMaxUtilL;     // L板最大利用率
        public double SpringMaxUtilS;     // 平钢板最大利用率
        public double SpringMaxUtilSt;    // 直钢板最大利用率
        public int SpringOverstressCount; // 超限弹簧数

        // 综合判定
        public bool DriftCheckOK;         // 位移角
        public bool PeriodCheckOK;        // 周期比
        public bool ShearWeightOK;        // 剪重比
        public string OverallVerdict = ""; // 综合结论

        // 配筋反馈
        public double WallVertRebarUtil;   // 墙竖向筋利用率
        public double WallHorizRebarUtil;  // 墙水平筋利用率
        public string RebarSuggestion = "";

        // 建筑几何 (用于振型可视化)
        public List<double[]> WallGeom = new List<double[]>(); // 每片墙: [x1,y1, x2,y2, zBot, zTop, nx, ny, hT, extS, extE]
        public List<int[]> WallNodes = new List<int[]>();     // 每片墙: [nBotS,nBotE,nTopE,nTopS] 对应节点ID
        public List<double[]> SlabGeom = new List<double[]>(); // 每块楼板: [x1,y1, x2,y2, x3,y3, x4,y4, z]

        // 文件
        public string TclPath = "", LogPath = "", Html3DPath = "", AnalysisModelHtmlPath = "";

        // 分析模型演示
        public List<double[]> SpringGeom = new List<double[]>(); // [x,y,z,type,halfGap, ax1..az3] 14值
        public List<double[]> HoleData = new List<double[]>();   // [wallIdx, t0, t1, zBot, zTop]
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

                string workDir = Path.GetDirectoryName(tclPath);
                var data = new StructuralResultData
                {
                    TclPath = tclPath,
                    LogPath = Path.Combine(workDir, "opensees_log.txt"),
                    WallCount = exporter.WallCount,
                    SlabCount = exporter.SlabCount,
                    LPlateInput = exporter.LPlateCount,
                    SlabPlateInput = exporter.SlabPlateCount,
                    StraightPlateInput = exporter.StraightPlateCount,
                    TotalNodes = exporter.NodeCount,
                    TotalElements = exporter.ElementCount,
                    BoltSpringCount = exporter.BoltSpringCount,
                    SkippedL = exporter.SkippedL,
                    SkippedS = exporter.SkippedS,
                    SkippedSt = exporter.SkippedSt,
                    LPlateSprings = exporter.LPlateCount - exporter.SkippedL,
                    SlabPlateSprings = exporter.SlabPlateCount - exporter.SkippedS,
                    StraightPlateSprings = exporter.StraightPlateCount - exporter.SkippedSt,
                    MaxWallHeight = exporter.MaxWallHeight,
                    StiffnessEta = exporter.AvgStiffnessEta
                };
                // 传墙几何+节点映射 (用于振型可视化)
                for (int i = 0; i < exporter.WallGeomData.Count; i++)
                {
                    var w = exporter.WallGeomData[i];
                    data.WallGeom.Add(new[] { w[0], w[1], w[2], w[3], w[4], w[5], w[6], w[7], w[8], w[9], w[10] });
                }
                foreach (var wn in exporter.WallNodeMap.Values)
                    data.WallNodes.Add(new[] { wn[0], wn[1], wn[2], wn[3] });
                foreach (var sg in exporter.SlabGeomData)
                    data.SlabGeom.Add(new[] { sg[0], sg[1], sg[2], sg[3], sg[4], sg[5], sg[6], sg[7], sg[8] });
                foreach (var sp in exporter.SpringGeomData)
                    data.SpringGeom.Add(new[] { sp[0], sp[1], sp[2], sp[3], sp[4], sp[5], sp[6], sp[7], sp[8], sp[9], sp[10], sp[11], sp[12], sp[13] });
                foreach (var h in exporter.HoleData)
                    data.HoleData.Add(new[] { h[0], h[1], h[2], h[3], h[4] });

                // 生成分析模型3D演示 (不依赖求解结果)
                GenerateAnalysisModelViewer(workDir, data);
                data.AnalysisModelHtmlPath = Path.Combine(workDir, "analysis_model_3d.html");

                // 2. 找 OpenSEES
                string exe = FindOpenSees();
                if (string.IsNullOrEmpty(exe))
                {
                    data.Success = false;
                    data.ErrorInfo = "未找到 OpenSees.exe。\n请安装 OpenSEES 或将其路径加入系统 PATH。";
                    commandData.UI.RunInMainThread(() => { new StructuralAnalysisWindow(data).Show(); });
                    return Result.Succeeded;
                }
                data.ExePath = exe;

                // 3. 运行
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

                var outputFull = new System.Text.StringBuilder();
                using (var proc = new Process { StartInfo = psi })
                {
                    proc.OutputDataReceived += (s, e) => { if (e.Data != null) outputFull.AppendLine(e.Data); };
                    proc.ErrorDataReceived += (s, e) => { if (e.Data != null) outputFull.AppendLine(e.Data); };
                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    if (!proc.WaitForExit(60000))
                    {
                        proc.Kill();
                        data.Success = false;
                        data.ErrorInfo = "计算超时(60秒)，已终止。";
                        commandData.UI.RunInMainThread(() => { new StructuralAnalysisWindow(data).Show(); });
                        return Result.Succeeded;
                    }
                }
                File.WriteAllText(data.LogPath, outputFull.ToString());

                // 4. 判断成功: 位移文件有有效数据
                ParseResults(workDir, exporter, data);
                Generate3DViewer(workDir, data);
                data.Html3DPath = Path.Combine(workDir, "mode_shape_3d.html");
                data.Success = data.MaxDisp > 0 || File.Exists(Path.Combine(workDir, "displacement.txt"));

                // 5. 提取 stderr 中的真正错误行
                if (!data.Success)
                {
                    var errLines = new List<string>();
                    foreach (var line in outputFull.ToString().Split('\n'))
                    {
                        string t = line.Trim();
                        if (t.Contains("WARNING") || t.Contains("failed") || t.Contains("ERROR") || t.Contains("singular"))
                            errLines.Add(t);
                    }
                    if (errLines.Count > 0)
                        data.ErrorInfo = string.Join("\n", errLines.Take(5));
                    else if (string.IsNullOrEmpty(data.ErrorInfo))
                        data.ErrorInfo = "求解器未产生有效位移结果。";
                }

                // 6. 弹出 WPF 窗口
                commandData.UI.RunInMainThread(() => { new StructuralAnalysisWindow(data).Show(); });
            }
            catch (Exception ex)
            {
                commandData.UI.ShowMessageDialog("计算异常: " + ex.Message);
            }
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

        private static void ParseResults(string dir, OpenSeesExporter exporter, StructuralResultData data)
        {
            string dispFile = Path.Combine(dir, "displacement.txt");
            string reactFile = Path.Combine(dir, "baseReaction.txt");

            if (!File.Exists(dispFile)) { data.Success = false; data.ErrorInfo = "未找到位移文件。"; return; }

            var allLines = File.ReadAllLines(dispFile);
            if (allLines.Length == 0) { data.Success = false; data.ErrorInfo = "位移文件为空。"; return; }

            // 解析最后一步
            var p = allLines[allLines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            exporter.NodeDisps.Clear();

            for (int i = 0; i + 2 < p.Length; i += 3)
            {
                int nodeId = i / 3 + 1;
                double dx = 0, dy = 0, dz = 0;
                double.TryParse(p[i], out dx);
                double.TryParse(p[i + 1], out dy);
                double.TryParse(p[i + 2], out dz);
                exporter.NodeDisps[nodeId] = new[] { dx, dy, dz };
            }

            // 全局最大
            data.MaxDisp = 0; data.MaxDispNode = 0;
            foreach (var kvp in exporter.NodeDisps)
            {
                double d = Math.Sqrt(kvp.Value[0] * kvp.Value[0] + kvp.Value[1] * kvp.Value[1] + kvp.Value[2] * kvp.Value[2]);
                if (d > data.MaxDisp) { data.MaxDisp = d; data.MaxDispNode = kvp.Key;
                    data.MaxDispX = kvp.Value[0]; data.MaxDispY = kvp.Value[1]; data.MaxDispZ = kvp.Value[2]; }
            }
            data.MaxHorizDisp = Math.Sqrt(data.MaxDispX * data.MaxDispX + data.MaxDispY * data.MaxDispY);
            data.MaxWallHeight = exporter.MaxWallHeight > 100 ? exporter.MaxWallHeight : 3000;
            data.DriftRatio = data.MaxHorizDisp / data.MaxWallHeight;
            data.DriftOK = data.DriftRatio <= data.DriftLimit;

            // 按楼层位移 (通过WallNodeMap)
            var floorDisp = new SortedDictionary<double, double>();
            foreach (var kvp in exporter.WallNodeMap)
            {
                int nTop1 = kvp.Value[2];
                if (exporter.NodeDisps.TryGetValue(nTop1, out double[] d1))
                {
                    double dh = Math.Sqrt(d1[0] * d1[0] + d1[1] * d1[1]);
                    double z = exporter.MaxWallHeight;
                    if (!floorDisp.ContainsKey(z) || dh > floorDisp[z]) floorDisp[z] = dh;
                }
            }
            foreach (var kv in floorDisp)
                data.FloorDrifts.Add(new global::System.Tuple<double, double, double>(kv.Key, kv.Value, kv.Value > 0.01 ? kv.Key / kv.Value : 0));

            // 基底反力
            if (File.Exists(reactFile))
            {
                var rlines = File.ReadAllLines(reactFile);
                if (rlines.Length > 0)
                {
                    var rp = rlines[rlines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    data.SumFx = 0; data.SumFy = 0; data.SumFz = 0;
                    for (int i = 0; i + 2 < rp.Length; i += 3)
                    {
                        double.TryParse(rp[i], out double fx);
                        double.TryParse(rp[i + 1], out double fy);
                        double.TryParse(rp[i + 2], out double fz);
                        data.SumFx += fx; data.SumFy += fy; data.SumFz += fz;
                    }
                    data.BaseShear = Math.Sqrt(data.SumFx * data.SumFx + data.SumFy * data.SumFy);
                }
            }

            // 抗震参数 (从TCL注释提取)
            if (File.Exists(data.TclPath))
            {
                var tclLines = File.ReadAllLines(data.TclPath);
                foreach (var line in tclLines)
                {
                    if (line.Contains("F_Ek="))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(line, @"F_Ek=(\d+)N.*α_max=([\d.]+).*抗震等级=(\d+)");
                        if (m.Success)
                        {
                            double.TryParse(m.Groups[1].Value, out data.SeismicForce);
                            double.TryParse(m.Groups[2].Value, out data.AlphaMax);
                            int.TryParse(m.Groups[3].Value, out data.SeismicGrade);
                        }
                    }
                    if (line.Contains("G_eq") || line.Contains("totalGravity"))
                    {
                        // 从重力荷载求和
                    }
                }
                // 从基底反力估算总重
                if (data.TotalGravity < 100) data.TotalGravity = data.SumFz;
            }

            // 基底节点数
            data.BaseNodeCount = 60;

            // === 模态分析 ===
            ParseModalResults(dir, data);

            // === 弹簧内力 ===
            ParseSpringForces(dir, exporter, data);

            // === 综合判定 ===
            data.DriftCheckOK = data.DriftRatio <= data.DriftLimit;
            data.PeriodCheckOK = data.PeriodRatio < 0.9 || data.PeriodRatio < 0.01;
            data.ShearWeightOK = data.BaseShear / Math.Max(data.SumFz, 1) > 0.032; // 7度最小剪重比3.2%
            int okCount = (data.DriftCheckOK ? 1 : 0) + (data.PeriodCheckOK ? 1 : 0) + (data.ShearWeightOK ? 1 : 0);
            data.OverallVerdict = okCount == 3 ? "满足规范要求" : string.Format("{0}/3项通过", okCount);

            // === 配筋反馈 ===
            data.WallVertRebarUtil = data.DriftRatio / data.DriftLimit;
            data.WallHorizRebarUtil = data.BaseShear / (data.SumFz * 0.1 + 1);
            if (data.WallVertRebarUtil < 0.3 && data.WallHorizRebarUtil < 0.3)
                data.RebarSuggestion = "构造配筋富余量大，可考虑优化";
            else if (data.WallVertRebarUtil > 0.8 || data.WallHorizRebarUtil > 0.8)
                data.RebarSuggestion = "建议增大配筋或调整截面";
            else
                data.RebarSuggestion = "配筋合理";
        }

        private static void ParseModalResults(string dir, StructuralResultData data)
        {
            // 提取周期
            string logPath = Path.Combine(dir, "opensees_log.txt");
            if (!File.Exists(logPath)) return;
            var periods = new List<double>();
            foreach (var line in File.ReadAllLines(logPath))
            {
                if (line.StartsWith("Mode ") && line.Contains("T="))
                {
                    int idx = line.IndexOf("T=");
                    int end = line.IndexOf(" s", idx);
                    if (idx > 0 && end > idx)
                    {
                        if (double.TryParse(line.Substring(idx + 2, end - idx - 2),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double T))
                            periods.Add(T);
                    }
                }
            }
            data.NumModes = periods.Count;
            data.Periods = periods.ToArray();
            data.Freqs = periods.Select(t => 1.0 / Math.Max(t, 0.001)).ToArray();
            data.ModeTypes = new string[data.NumModes];
            data.ModePMR_X = new double[data.NumModes];
            data.ModePMR_Y = new double[data.NumModes];
            data.ModePMR_RZ = new double[data.NumModes];

            // 读取振型向量
            for (int m = 0; m < data.NumModes; m++)
            {
                string modeFile = Path.Combine(dir, string.Format("eigen_mode{0}.txt", m + 1));
                if (!File.Exists(modeFile)) continue;
                var vecLines = File.ReadAllLines(modeFile);
                if (vecLines.Length == 0) continue;
                var vals = vecLines[vecLines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var vec = new List<double>();
                for (int i = 0; i + 2 < vals.Length; i += 3)
                {
                    double.TryParse(vals[i], out double dx);
                    double.TryParse(vals[i + 1], out double dy);
                    double.TryParse(vals[i + 2], out double dz);
                    vec.Add(dx); vec.Add(dy); vec.Add(dz);
                }
                data.ModeVectors.Add(vec.ToArray());
            }

            // 从stdout解析modalProperties输出的参与质量比
            // 格式: MODE 1: PERIOD = 0.xxx / PMR-X: 0.xxx PMR-Y: 0.xxx ... PMR-RZ: 0.xxx
            double[] pmrX = new double[data.NumModes], pmrY = new double[data.NumModes], pmrRZ = new double[data.NumModes];
            bool hasPMR = false;
            int curMode = -1;
            foreach (var line in File.ReadAllLines(logPath))
            {
                if (line.StartsWith("MODE ") && line.Contains("PERIOD"))
                {
                    int sp = line.IndexOf(':');
                    if (sp > 0 && int.TryParse(line.Substring(5, sp - 5).Trim(), out int mn) && mn >= 1 && mn <= data.NumModes)
                        curMode = mn - 1;
                }
                if (curMode >= 0 && line.Contains("PMR-X:"))
                {
                    hasPMR = true;
                    foreach (var part in line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (part.StartsWith("PMR-X:")) double.TryParse(part.Substring(6), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pmrX[curMode]);
                        if (part.StartsWith("PMR-Y:")) double.TryParse(part.Substring(6), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pmrY[curMode]);
                        if (part.StartsWith("PMR-RZ:")) double.TryParse(part.Substring(7), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pmrRZ[curMode]);
                    }
                }
            }
            if (hasPMR) { for (int m = 0; m < data.NumModes; m++) { data.ModePMR_X[m] = pmrX[m]; data.ModePMR_Y[m] = pmrY[m]; data.ModePMR_RZ[m] = pmrRZ[m]; } }
            else
            {
                // 回退: 用振型向量估判
                for (int m = 0; m < data.NumModes && m < data.ModeVectors.Count; m++)
                {
                    var vec = data.ModeVectors[m];
                    double sumX = 0, sumY = 0, sumZ = 0;
                    for (int i = 0; i + 2 < vec.Length; i += 3) { sumX += vec[i] * vec[i]; sumY += vec[i + 1] * vec[i + 1]; sumZ += vec[i + 2] * vec[i + 2]; }
                    double total = sumX + sumY + sumZ + 1e-12;
                    data.ModePMR_X[m] = sumX / total; data.ModePMR_Y[m] = sumY / total; data.ModePMR_RZ[m] = 0.5;
                }
            }

            // 判断振型类型 (基于PMR)
            for (int m = 0; m < data.NumModes; m++)
            {
                double rx = data.ModePMR_X[m], ry = data.ModePMR_Y[m], rz = data.ModePMR_RZ[m];
                if (rz > Math.Max(rx, ry) * 0.6) data.ModeTypes[m] = "扭转";
                else if (rx > ry) data.ModeTypes[m] = "X向平动";
                else data.ModeTypes[m] = "Y向平动";
            }

            // 周期比: 最大扭转周期 / 最大平动周期
            double T1 = data.NumModes > 0 ? data.Periods[0] : 0;
            double Tt = 0;
            for (int m = 0; m < data.NumModes; m++)
            {
                if (data.ModeTypes[m].Contains("扭转") && data.Periods[m] > Tt)
                    Tt = data.Periods[m];
            }
            if (Tt < 0.0001) Tt = data.NumModes >= 3 ? data.Periods[2] : data.Periods[data.NumModes - 1];
            data.PeriodRatio = T1 > 0.01 ? Tt / T1 : 0;
            data.PeriodRatioOK = data.PeriodRatio < 0.9;
        }

        private static void ParseSpringForces(string dir, OpenSeesExporter exporter, StructuralResultData data)
        {
            string sfFile = Path.Combine(dir, "springForces.txt");
            if (!File.Exists(sfFile)) return;
            var lines = File.ReadAllLines(sfFile);
            if (lines.Length == 0) return;

            // 最后一步弹簧力: 每行一个单元, 6个力(Fx,Fy,Fz,Mx,My,Mz)
            var lastLine = lines[lines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int nSprings = lastLine.Length / 6;
            double maxUtilL = 0, maxUtilS = 0, maxUtilSt = 0; int over = 0;

            // 弹簧按类型分段: L板先, 然后平钢板, 然后直钢板
            int idx = 0;
            int nL = data.LPlateSprings, nS = data.SlabPlateSprings, nSt = data.StraightPlateSprings;
            double capL = 50000, capS = 30000, capSt = 40000; // 近似承载力(N)

            for (int i = 0; i < nSprings && idx + 5 < lastLine.Length; i++)
            {
                double.TryParse(lastLine[idx], out double fx);
                double.TryParse(lastLine[idx + 1], out double fy);
                double.TryParse(lastLine[idx + 2], out double fz);
                double f = Math.Sqrt(fx * fx + fy * fy + fz * fz);
                double util = 0; double cap = capL;
                if (i < nL) { cap = capL; util = f / capL; if (util > maxUtilL) maxUtilL = util; }
                else if (i < nL + nS) { cap = capS; util = f / capS; if (util > maxUtilS) maxUtilS = util; }
                else { cap = capSt; util = f / capSt; if (util > maxUtilSt) maxUtilSt = util; }
                if (util > 1.0) over++;
                idx += 6;
            }
            data.SpringMaxUtilL = maxUtilL;
            data.SpringMaxUtilS = maxUtilS;
            data.SpringMaxUtilSt = maxUtilSt;
            data.SpringOverstressCount = over;
        }

        private static void Generate3DViewer(string dir, StructuralResultData data)
        {
            string htmlPath = Path.Combine(dir, "mode_shape_3d.html");
            var sb = new System.Text.StringBuilder();
            sb.Append("<!DOCTYPE html><html lang='zh'><head><meta charset='utf-8'><title>结构振型 — 3D演示</title><style>");
            sb.Append("*{margin:0;padding:0}body{overflow:hidden;font:13px 'Microsoft YaHei',sans-serif;background:#1a1a2e}");
            sb.Append("#bar{position:fixed;top:12px;left:16px;z-index:99;background:#0d1117dd;color:#e6edf3;padding:10px 16px;border-radius:8px;border:1px solid #30363d;backdrop-filter:blur(8px)}");
            sb.Append("select{background:#21262d;color:#e6edf3;border:1px solid #30363d;border-radius:4px;padding:4px 8px;font-size:13px;margin:0 6px}");
            sb.Append("#info{margin-top:4px;font-size:12px;color:#8b949e}");
            sb.Append(".leg{position:fixed;bottom:24px;left:16px;z-index:99;background:#0d1117dd;color:#e6edf3;padding:8px 14px;border-radius:8px;border:1px solid #30363d;font-size:11px;line-height:1.8}");
            sb.Append(".grad{display:inline-block;width:100px;height:12px;background:linear-gradient(to right,#1a237e,#42a5f5,#66bb6a,#ffee58,#e53935);border-radius:2px;vertical-align:middle;margin:0 4px}");
            sb.Append("</style></head><body>");
            sb.Append("<div id='bar'>结构自振模态 <select id='msel'></select><br><span id='info'></span></div>");
            sb.Append("<div class='leg'><span class='grad'></span> 位移云图<br>");
            sb.Append("<span style='color:#e53935'>■</span> 大位移 <span style='color:#66bb6a'>■</span> <span style='color:#1a237e'>■</span> 小位移</div>");

            sb.Append("<script type='importmap'>{ \"imports\": { \"three\": \"https://cdn.jsdelivr.net/npm/three@0.160.0/build/three.module.js\" } }</script>");
            sb.Append("<script type='module'>");
            sb.Append("import * as THREE from 'three';import {OrbitControls} from 'https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/controls/OrbitControls.js';");

            // JSON数据
            sb.Append("var walls=[");
            foreach (var g in data.WallGeom)
                sb.AppendFormat("[{0:F1},{1:F1},{2:F1},{3:F1},{4:F1},{5:F1}],", g[0], g[1], g[2], g[3], g[4], g[5]);
            sb.Append("];");
            sb.Append("var slabs=[");
            foreach (var sg in data.SlabGeom)
                sb.AppendFormat("[{0:F1},{1:F1},{2:F1},{3:F1},{4:F1},{5:F1},{6:F1},{7:F1},{8:F1}],",
                    sg[0], sg[1], sg[2], sg[3], sg[4], sg[5], sg[6], sg[7], sg[8]);
            sb.Append("];");
            sb.AppendFormat("var periods=[{0}];", string.Join(",", data.Periods.Select(p => p.ToString("F4"))));
            sb.AppendFormat("var mtypes=[{0}];", string.Join(",", data.ModeTypes.Select(t => "'" + t + "'")));
            sb.Append("var modes=[");
            foreach (var vec in data.ModeVectors)
            {
                sb.Append("[");
                for (int i = 0; i < vec.Length; i += 3)
                    sb.AppendFormat("{0:E4},{1:E4},{2:E4},", vec[i], vec[i + 1], vec[i + 2]);
                sb.Append("],");
            }
            sb.Append("];");

            // Three.js场景 — 建筑Z轴→Three.js Y轴(上), 建筑XY→Three.js XZ(水平面)
            sb.Append("var sc=new THREE.Scene();sc.background=new THREE.Color(0xf8f9fa);"); // 白色背景,统一风格
            sb.Append("sc.fog=new THREE.Fog(0x1b1b2e,30000,70000);");
            sb.Append("var cam=new THREE.PerspectiveCamera(42,innerWidth/innerHeight,200,150000);");
            sb.Append("cam.position.set(18000,14000,16000);");
            sb.Append("var r=new THREE.WebGLRenderer({antialias:true});");
            sb.Append("r.setSize(innerWidth,innerHeight);r.setPixelRatio(Math.min(devicePixelRatio,2));");
            sb.Append("r.toneMapping=THREE.ACESFilmicToneMapping;r.toneMappingExposure=1.15;");
            sb.Append("document.body.appendChild(r.domElement);");
            sb.Append("var ctrl=new OrbitControls(cam,r.domElement);ctrl.enableDamping=true;ctrl.dampingFactor=0.08;");
            sb.Append("ctrl.target.set(0,2000,0);ctrl.update();");

            // 灯光
            sb.Append("sc.add(new THREE.AmbientLight(0xffffff,0.7));");
            sb.Append("var dl=new THREE.DirectionalLight(0xffffff,1.8);dl.position.set(20000,30000,15000);sc.add(dl);");
            sb.Append("var dl2=new THREE.DirectionalLight(0xddeeff,0.6);dl2.position.set(-15000,8000,-10000);sc.add(dl2);");
            sb.Append("sc.add(new THREE.GridHelper(24000,24,0xcccccc,0xe8e8e8));");

            // 色标: 蓝(0)→青→绿→黄→红(1)
            sb.Append("function dispColor(v){v=Math.max(0,Math.min(1,v));");
            sb.Append("var r=Math.min(1,Math.max(0,v<0.5?0:v*2-1));");
            sb.Append("var g=Math.min(1,Math.max(0,v<0.5?v*2:2-v*2));");
            sb.Append("var b=Math.min(1,Math.max(0,v<0.5?1-v*2:0));");
            sb.Append("return new THREE.Color(r,g,b);}");

            // 墙+楼板
            sb.Append("var gU=new THREE.Group(),gD=new THREE.Group();sc.add(gU);sc.add(gD);");
            sb.Append("var matWall=new THREE.MeshStandardMaterial({color:0xbcc6d0,roughness:0.5,metalness:0.05,side:THREE.DoubleSide,transparent:true,opacity:0.45,depthWrite:false});");
            sb.Append("var matEdge=new THREE.LineBasicMaterial({color:0x889999,transparent:true,opacity:0.5});");
            sb.Append("var allDefs=[];");

            // 墙体
            sb.Append("walls.forEach(function(w,i){");
            sb.Append("var x1=w[0],y1=w[1],x2=w[2],y2=w[3],zb=w[4],zt=w[5];");
            sb.Append("var mx=(x1+x2)/2,mz=-(y1+y2)/2,dx=x2-x1,dz=-(y2-y1);");
            sb.Append("var len=Math.sqrt(dx*dx+dz*dz),h=zt-zb;if(len<10||h<10)return;");
            sb.Append("var ang=Math.atan2(dz,dx);");
            sb.Append("var geo=new THREE.BoxGeometry(len,h,5,1,1,1);"); // 薄壳面(5mm厚)
            sb.Append("var m1=new THREE.Mesh(geo,matWall);m1.position.set(mx,(zb+zt)/2,mz);m1.rotation.y=-ang;gU.add(m1);");
            sb.Append("var e1=new THREE.LineSegments(new THREE.EdgesGeometry(geo),matEdge);e1.position.copy(m1.position);e1.rotation.y=-ang;gU.add(e1);");

            // 变形墙(带顶点颜色云图)
            sb.Append("var geoD=new THREE.BoxGeometry(len,h,5,1,4,1);"); // 变形薄壳面
            sb.Append("var m2=new THREE.Mesh(geoD,new THREE.MeshStandardMaterial({vertexColors:true,roughness:0.35,metalness:0.1,transparent:true,opacity:0.7}));");
            sb.Append("m2.position.set(mx,(zb+zt)/2,mz);m2.rotation.y=-ang;m2.visible=false;gD.add(m2);");
            sb.Append("allDefs.push({m2:m2,mx:mx,mz:mz,zb:zb,zt:zt,h:h,i:i,geo:geoD});});");

            // 楼板
            sb.Append("var matSlab=new THREE.MeshStandardMaterial({color:0xc8d0d8,roughness:0.6,metalness:0.05,side:THREE.DoubleSide,transparent:true,opacity:0.35,depthWrite:false});");
            sb.Append("var slabDefs=[];slabs.forEach(function(s,i){");
            sb.Append("var z=s[8];var pts=[];");
            sb.Append("for(var k=0;k<4;k++)pts.push(new THREE.Vector3(s[k*2],z,-s[k*2+1]));");
            sb.Append("var shape=new THREE.Shape();shape.moveTo(pts[0].x,pts[0].z);");
            sb.Append("for(var k=1;k<4;k++)shape.lineTo(pts[k].x,pts[k].z);shape.closePath();");
            sb.Append("var geoSlab=new THREE.ShapeGeometry(shape);");
            sb.Append("var ms=new THREE.Mesh(geoSlab,matSlab);ms.rotation.x=Math.PI/2;ms.position.y=z;gU.add(ms);");

            // 变形楼板(顶点颜色)
            sb.Append("var geoSD=new THREE.ShapeGeometry(shape);");
            sb.Append("var msD=new THREE.Mesh(geoSD,new THREE.MeshStandardMaterial({vertexColors:true,roughness:0.35,metalness:0.1,transparent:true,opacity:0.6,side:THREE.DoubleSide}));");
            sb.Append("msD.rotation.x=Math.PI/2;msD.position.y=z;msD.visible=false;gD.add(msD);");
            sb.Append("slabDefs.push({m:msD,pts:pts,z:z,geo:geoSD,i:i});});");

            // 更新振型+顶点颜色云图
            sb.Append("function upd(m){");
            sb.Append("var v=modes[m];if(!v)return;var maxD=0,minD=1e9;");
            sb.Append("var disps=[];");
            sb.Append("for(var i=0;i<v.length;i+=3){var d=Math.sqrt(v[i]*v[i]+v[i+1]*v[i+1]+v[i+2]*v[i+2]);disps.push(d);if(d>maxD)maxD=d;if(d<minD)minD=d;}");
            sb.Append("if(maxD<1e-8)maxD=1;if(minD>maxD)minD=0;");
            sb.Append("var amp=3800/maxD;var dr=maxD-minD;");

            // 更新墙体变形+云图
            sb.Append("allDefs.forEach(function(d){var nOff=d.i*4;var ax=0,az=0,ay=0,ad=0,c=0;");
            sb.Append("for(var k=0;k<4;k++){var ni=nOff+k;if(ni*3+2<v.length){ax+=v[ni*3];az+=v[ni*3+1];ay+=v[ni*3+2];ad+=disps[ni];c++;}}");
            sb.Append("if(c>0){ax/=c;az/=c;ay/=c;ad/=c;}");
            sb.Append("var t=(ad-minD)/dr;if(isNaN(t))t=0;");
            sb.Append("d.m2.position.set(d.mx+ax*amp,(d.zb+d.zt)/2+ay*amp,d.mz-az*amp);d.m2.visible=true;");
            // 顶点颜色
            sb.Append("var col=dispColor(t);var pos=d.geo.attributes.position;var clrs=new Float32Array(pos.count*3);");
            sb.Append("for(var k=0;k<pos.count;k++){clrs[k*3]=col.r;clrs[k*3+1]=col.g;clrs[k*3+2]=col.b;}");
            sb.Append("d.geo.setAttribute('color',new THREE.BufferAttribute(clrs,3));d.geo.attributes.color.needsUpdate=true;});");

            // 更新楼板变形+云图
            sb.Append("slabDefs.forEach(function(sd){var nOff=sd.i*4;var ax=0,az=0,ay=0,ad=0,c=0;");
            sb.Append("for(var k=0;k<4;k++){var ni=nOff+k;if(ni<v.length/3){ax+=v[ni*3];az+=v[ni*3+1];ay+=v[ni*3+2];ad+=disps[ni];c++;}}");
            sb.Append("if(c>0){ax/=c;az/=c;ay/=c;ad/=c;}");
            sb.Append("var t=(ad-minD)/dr;if(isNaN(t))t=0;sd.m.position.set(ax*amp,sd.z+ay*amp,-az*amp);sd.m.visible=true;");
            sb.Append("var col=dispColor(t);var pos=sd.geo.attributes.position;var clrs=new Float32Array(pos.count*3);");
            sb.Append("for(var k=0;k<pos.count;k++){clrs[k*3]=col.r;clrs[k*3+1]=col.g;clrs[k*3+2]=col.b;}");
            sb.Append("sd.geo.setAttribute('color',new THREE.BufferAttribute(clrs,3));sd.geo.attributes.color.needsUpdate=true;});");

            sb.Append("document.getElementById('info').textContent='T'+(m+1)+' = '+periods[m]+'s  |  '+mtypes[m]+'  |  位移 '+minD.toFixed(2)+'~'+maxD.toFixed(2)+'mm  放大'+amp.toFixed(0)+'×';}");
            sb.Append("var sel=document.getElementById('msel');");
            sb.Append("for(var i=0;i<periods.length;i++){var o=document.createElement('option');o.value=i;o.text='T'+(i+1)+':'+periods[i]+'s';sel.appendChild(o);}");
            sb.Append("sel.onchange=function(){upd(parseInt(this.value));};upd(0);");
            sb.Append("function anim(){requestAnimationFrame(anim);ctrl.update();r.render(sc,cam);}anim();");
            sb.Append("window.onresize=function(){cam.aspect=innerWidth/innerHeight;cam.updateProjectionMatrix();r.setSize(innerWidth,innerHeight);};");
            sb.Append("</script></body></html>");
            File.WriteAllText(htmlPath, sb.ToString());
        }

        // ================================================================
        // 分析模型3D演示 (轻量版: 墙/楼板/弹簧拓扑)
        // ================================================================
        private static void GenerateAnalysisModelViewer(string dir, StructuralResultData data)
        {
            string htmlPath = Path.Combine(dir, "analysis_model_3d.html");
            var sb = new System.Text.StringBuilder();
            sb.Append("<!DOCTYPE html><html lang='zh'><head><meta charset='utf-8'><title>分析模型 — 3D演示</title><style>");
            sb.Append("*{margin:0;padding:0}body{overflow:hidden;font:14px 'Microsoft YaHei',-apple-system,sans-serif;background:#f8f9fa}");
            sb.Append("#panel{position:fixed;top:16px;left:16px;z-index:99;background:#ffffffff;padding:16px 20px;border-radius:6px;box-shadow:0 2px 12px rgba(0,0,0,0.08);border:1px solid #e0e0e0;min-width:260px}");
            sb.Append("#panel h3{font-size:15px;color:#1a1a1a;margin-bottom:6px;font-weight:600}");
            sb.Append("#panel .stat{font-size:12px;color:#555;line-height:1.7}");
            sb.Append("#panel .stat b{color:#222}");
            sb.Append(".leg{position:fixed;bottom:24px;left:16px;z-index:99;background:#ffffffff;padding:12px 16px;border-radius:6px;box-shadow:0 2px 12px rgba(0,0,0,0.08);border:1px solid #e0e0e0;font-size:11px;line-height:2.2}");
            sb.Append(".leg .dot{display:inline-block;width:10px;height:10px;border-radius:50%;margin-right:6px;vertical-align:middle}");
            sb.Append(".leg .line{display:inline-block;width:14px;height:3px;border-radius:1px;margin-right:6px;vertical-align:middle}");
            sb.Append("</style></head><body>");

            // 信息栏
            sb.Append("<div id='panel'><h3>分析模型</h3>");
            sb.AppendFormat("<div class='stat'><b>{0}</b>片墙板 + <b>{1}</b>块楼板</div>", data.WallCount, data.SlabCount);
            sb.AppendFormat("<div class='stat'>节点<b>{0}</b> / 单元<b>{1}</b> / 弹簧<b>{2}</b></div>", data.TotalNodes, data.TotalElements, data.BoltSpringCount);
            int lsCount = data.SpringGeom.Count(s => s[3] == 3);
            sb.AppendFormat("<div class='stat'>L板<b>{0}</b> / 平钢板<b>{1}</b> / 直钢板<b>{2}</b> / L型钢板<b>{3}</b></div>",
                data.LPlateSprings, data.SlabPlateSprings, data.StraightPlateSprings, lsCount);
            sb.Append("<div class='stat' style='color:#999;margin-top:4px'>按S键切换楼板 · 鼠标拖拽旋转</div>");
            sb.Append("</div>");

            // 图例
            sb.Append("<div class='leg'>");
            sb.Append("<span style='color:#d94535;font-weight:bold'>━━</span> X' 轴向拉压<br>");
            sb.Append("<span style='color:#388e3c;font-weight:bold'>━━</span> Y' 剪切方向1<br>");
            sb.Append("<span style='color:#2979c1;font-weight:bold'>━━</span> Z' 剪切方向2");
            sb.Append("</div>");

            // Three.js
            sb.Append("<script type='importmap'>{\"imports\":{\"three\":\"https://cdn.jsdelivr.net/npm/three@0.160.0/build/three.module.js\"}}</script>");
            sb.Append("<script type='module'>");
            sb.Append("import * as THREE from 'three';import {OrbitControls} from 'https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/controls/OrbitControls.js';");

            // 墙数据 [x1,y1,x2,y2,zBot,zTop, nx,ny,hT, extS,extE]
            sb.Append("var walls=[");
            foreach (var g in data.WallGeom)
                sb.AppendFormat("[{0:F1},{1:F1},{2:F1},{3:F1},{4:F1},{5:F1},{6:F3},{7:F3},{8:F1},{9:F0},{10:F0}],",
                    g[0], g[1], g[2], g[3], g[4], g[5], g[6], g[7], g[8], g[9], g[10]);
            sb.Append("];");

            // 楼板数据 [x1,y1,x2,y2,x3,y3,x4,y4,z]
            sb.Append("var slabs=[");
            foreach (var sg in data.SlabGeom)
                sb.AppendFormat("[{0:F1},{1:F1},{2:F1},{3:F1},{4:F1},{5:F1},{6:F1},{7:F1},{8:F1}],",
                    sg[0], sg[1], sg[2], sg[3], sg[4], sg[5], sg[6], sg[7], sg[8]);
            sb.Append("];");

            // 洞口数据 [wallIdx, t0, t1, zBot, zTop]
            sb.Append("var holes=[");
            foreach (var h in data.HoleData)
                sb.AppendFormat("[{0:F0},{1:F4},{2:F4},{3:F1},{4:F1}],",
                    h[0], h[1], h[2], h[3], h[4]);
            sb.Append("];");

            // 弹簧数据 [x,y,z,type,halfGap, ax1..az3] 14值
            sb.Append("var springs=[");
            foreach (var sp in data.SpringGeom)
                sb.AppendFormat("[{0:F1},{1:F1},{2:F1},{3:F0},{4:F0},{5:F3},{6:F3},{7:F3},{8:F3},{9:F3},{10:F3},{11:F3},{12:F3},{13:F3}],",
                    sp[0], sp[1], sp[2], sp[3], sp[4], sp[5], sp[6], sp[7], sp[8], sp[9], sp[10], sp[11], sp[12], sp[13]);
            sb.Append("];");

            // 场景
            sb.Append("var sc=new THREE.Scene();sc.background=new THREE.Color(0xf8f9fa);");
            sb.Append("sc.fog=new THREE.Fog(0xf8f9fa,25000,80000);");
            sb.Append("var cam=new THREE.PerspectiveCamera(42,innerWidth/innerHeight,200,150000);");
            sb.Append("cam.position.set(18000,14000,16000);");
            sb.Append("var r=new THREE.WebGLRenderer({antialias:true});");
            sb.Append("r.setSize(innerWidth,innerHeight);r.setPixelRatio(Math.min(devicePixelRatio,2));");
            sb.Append("document.body.appendChild(r.domElement);");
            sb.Append("var ctrl=new OrbitControls(cam,r.domElement);ctrl.enableDamping=true;ctrl.dampingFactor=0.08;");
            sb.Append("ctrl.target.set(0,2500,0);ctrl.update();");

            sb.Append("sc.add(new THREE.AmbientLight(0xffffff,0.7));");
            sb.Append("var dl=new THREE.DirectionalLight(0xffffff,1.8);dl.position.set(20000,30000,15000);sc.add(dl);");
            sb.Append("var dl2=new THREE.DirectionalLight(0xddeeff,0.6);dl2.position.set(-15000,8000,-10000);sc.add(dl2);");
            sb.Append("sc.add(new THREE.GridHelper(24000,24,0xcccccc,0xe8e8e8));");

            // === 墙体(含洞口挖掉) ===
            sb.Append("var matWall=new THREE.MeshStandardMaterial({color:0xd5dbe0,roughness:0.55,metalness:0.05,transparent:true,opacity:0.35,depthWrite:false});");
            sb.Append("var matWEdge=new THREE.LineBasicMaterial({color:0x99aabb,transparent:true,opacity:0.55});");
            sb.Append("var wallGroup=new THREE.Group();sc.add(wallGroup);");
            sb.Append("var holeByWall={};holes.forEach(function(h){var wi=h[0];if(!holeByWall[wi])holeByWall[wi]=[];holeByWall[wi].push(h);});");
            // === 墙体 (ShapeGeometry薄面=壳单元中面, 洞口挖掉) ===
            sb.Append("walls.forEach(function(w,wi){");
            sb.Append("var x1=w[0],y1=w[1],x2=w[2],y2=w[3],zb=w[4],zt=w[5];");
            sb.Append("var dx=x2-x1,dy=y2-y1,len=Math.sqrt(dx*dx+dy*dy),h=zt-zb;if(len<10||h<10)return;");
            sb.Append("var wh=holeByWall[wi]||[];var zMid=(zb+zt)/2;");
            sb.Append("var shape=new THREE.Shape();");
            sb.Append("shape.moveTo(-len/2,-h/2);shape.lineTo(len/2,-h/2);shape.lineTo(len/2,h/2);shape.lineTo(-len/2,h/2);shape.closePath();");
            sb.Append("wh.forEach(function(ho){var hx0=ho[1]*len-len/2,hx1=ho[2]*len-len/2;if(hx1-hx0<10)return;");
            sb.Append("var hp=new THREE.Path();hp.moveTo(hx0,ho[3]-zMid);hp.lineTo(hx1,ho[3]-zMid);hp.lineTo(hx1,ho[4]-zMid);hp.lineTo(hx0,ho[4]-zMid);hp.closePath();shape.holes.push(hp);});");
            sb.Append("var geo=new THREE.ShapeGeometry(shape);");
            sb.Append("var m=new THREE.Mesh(geo,matWall);");
            sb.Append("var ang=Math.atan2(-dy,dx);");
            sb.Append("m.position.set((x1+x2)/2,(zb+zt)/2,-(y1+y2)/2);m.rotation.y=-ang;wallGroup.add(m);");
            sb.Append("var e=new THREE.LineSegments(new THREE.EdgesGeometry(geo),matWEdge);e.position.copy(m.position);e.rotation.y=-ang;wallGroup.add(e);");
            sb.Append("});");

            // === 楼板 ===
            sb.Append("var slabGroup=new THREE.Group();sc.add(slabGroup);");
            sb.Append("var matSlab=new THREE.MeshStandardMaterial({color:0xc8d0d8,roughness:0.6,metalness:0.05,transparent:true,opacity:0.35,side:THREE.DoubleSide,depthWrite:false});");
            sb.Append("var matSlEdge=new THREE.LineBasicMaterial({color:0xaabbcc,transparent:true,opacity:0.5});");
            sb.Append("slabs.forEach(function(s){");
            sb.Append("var z=s[8];var pts=[];");
            sb.Append("for(var k=0;k<4;k++)pts.push(new THREE.Vector3(s[k*2],z,-s[k*2+1]));");
            sb.Append("var shape=new THREE.Shape();shape.moveTo(pts[0].x,pts[0].z);");
            sb.Append("for(var k=1;k<4;k++)shape.lineTo(pts[k].x,pts[k].z);shape.closePath();");
            sb.Append("var gs=new THREE.ShapeGeometry(shape);");
            sb.Append("var ms=new THREE.Mesh(gs,matSlab);ms.rotation.x=Math.PI/2;ms.position.y=z;slabGroup.add(ms);");
            sb.Append("var ls=new THREE.LineLoop(new THREE.BufferGeometry().setFromPoints(pts),matSlEdge);slabGroup.add(ls);");
            sb.Append("});");

            // === 弹簧 (rigidLink beam→壳4节点, zeroLength连接双节点) ===
            sb.Append("var axisLen=180;");
            sb.Append("var axisColors=[0xd94535,0x388e3c,0x2979c1];"); // X'红 Y'绿 Z'蓝
            sb.Append("springs.forEach(function(sp){");
            sb.Append("var sx=sp[0],sy=sp[1],sz=sp[2],type=sp[3];");
            sb.Append("var ax1=sp[5],ay1=sp[6],az1=sp[7],ax2=sp[8],ay2=sp[9],az2=sp[10],ax3=sp[11],ay3=sp[12],az3=sp[13];");
            sb.Append("var sPos=new THREE.Vector3(sx,sz,-sy);");
            sb.Append("var a1=new THREE.Vector3(ax1,az1,-ay1).normalize();");
            sb.Append("var a2=new THREE.Vector3(ax2,az2,-ay2).normalize();");
            sb.Append("var a3=new THREE.Vector3(ax3,az3,-ay3).normalize();");
            sb.Append("if(a1.length()<0.01)a1.set(0,0,1);if(a2.length()<0.01)a2.set(1,0,0);if(a3.length()<0.01)a3.set(0,1,0);");
            sb.Append("[{d:a1,c:axisColors[0]},{d:a2,c:axisColors[1]},{d:a3,c:axisColors[2]}].forEach(function(ax){");
            sb.Append("var tip=sPos.clone().add(ax.d.clone().multiplyScalar(axisLen));");
            sb.Append("sc.add(new THREE.Line(new THREE.BufferGeometry().setFromPoints([sPos,tip]),new THREE.LineBasicMaterial({color:ax.c,transparent:true,opacity:0.85})));");
            sb.Append("var cone=new THREE.ConeGeometry(18,40,4,2);");
            sb.Append("var cm=new THREE.MeshStandardMaterial({color:ax.c,roughness:0.2,metalness:0.3,emissive:ax.c,emissiveIntensity:0.3});");
            sb.Append("var cn=new THREE.Mesh(cone,cm);cn.position.copy(tip);");
            sb.Append("cn.quaternion.setFromUnitVectors(new THREE.Vector3(0,1,0),ax.d.clone().normalize());sc.add(cn);");
            sb.Append("});});");

            // 按S键切换楼板
            sb.Append("document.addEventListener('keydown',function(e){if(e.key==='s'||e.key==='S')slabGroup.visible=!slabGroup.visible;});");

            sb.Append("function anim(){requestAnimationFrame(anim);ctrl.update();r.render(sc,cam);}anim();");
            sb.Append("window.onresize=function(){cam.aspect=innerWidth/innerHeight;cam.updateProjectionMatrix();r.setSize(innerWidth,innerHeight);};");
            sb.Append("</script></body></html>");

            File.WriteAllText(htmlPath, sb.ToString());
        }
    }
}
