using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace Axisnetextr
{
    public sealed class AnalysisIfcExportOptions
    {
        public bool ExportWalls = true, ExportSlabs = true, ExportPlates = true, ExportOpenings = true, ExportBolts = true, ExportMaterials = true;
    }

    public sealed class AnalysisIfcModelSummary
    {
        public int WallCount, SlabCount, PlateCount, OpeningCount, BoltCount, OrphanOpeningCount;
        public int TotalCount { get { return WallCount + SlabCount + PlateCount + OpeningCount + BoltCount; } }
    }

    public sealed class AnalysisIfcExporter
    {
        private readonly Document document;
        private readonly List<DbElement> elements;
        private readonly List<EbWallPanel> walls;
        private readonly List<EbWallHole> holes;
        private int nextId = 1;
        private readonly List<string> data = new List<string>();
        private readonly Dictionary<string, int> materialIds = new Dictionary<string, int>();
        private readonly Dictionary<string, int> productIds = new Dictionary<string, int>();
        private int ownerHistory, context, storey, originPlacement;

        public AnalysisIfcExporter(Document doc)
        {
            document = doc;
            elements = doc.ApiElements == null ? new List<DbElement>() : doc.ApiElements.OfType<DbElement>().GroupBy(e => e.UniqueId).Select(g => g.First()).ToList();
            walls = elements.OfType<EbWallPanel>().ToList();
            holes = elements.OfType<EbWallHole>().ToList();
        }

        public AnalysisIfcModelSummary Inspect()
        {
            var s = new AnalysisIfcModelSummary();
            s.WallCount = walls.Count; s.SlabCount = elements.OfType<EbSlab>().Count();
            s.PlateCount = elements.Count(IsPlate);
            foreach (var h in holes) { if (FindHost(h) == null) s.OrphanOpeningCount++; else s.OpeningCount++; }
            s.BoltCount = elements.Where(IsPlate).Sum(BoltPointsForPlate);
            return s;
        }

        public AnalysisIfcModelSummary Export(string path, AnalysisIfcExportOptions options)
        {
            nextId = 1; data.Clear(); materialIds.Clear(); productIds.Clear();
            BuildHeader();
            var contained = new List<int>();
            int wallNo = 0, slabNo = 0, plateNo = 0, openingNo = 0, boltNo = 0;

            if (options.ExportWalls)
                foreach (var wall in walls)
                {
                    var wallHoles = holes.Where(h => FindHost(h) == wall).ToList();
                    var boxes = WallBoxes(wall, wallHoles); if (boxes.Count == 0) continue;
                    string name = "WALL-" + (++wallNo).ToString("D4");
                    int product = AddProduct("IFCWALL", wall.UniqueId, name, "ShearWall", AddMultiBrepShape(boxes), ".NOTDEFINED.");
                    productIds[wall.UniqueId] = product; contained.Add(product);
                    AddProperties(product, name, new Dictionary<string, object> { { "EasyBIM_UID", wall.UniqueId }, { "ElementCategory", "WallPanel" }, { "Thickness", wall.Thickness }, { "BottomElevation", wall.BotBaseElev }, { "TopElevation", wall.TopBaseElev }, { "ConcreteStrength", wall.MaterialStrength.ToString() } });
                    if (options.ExportMaterials) AssociateMaterial(product, "Concrete-" + wall.MaterialStrength);
                }

            if (options.ExportSlabs)
                foreach (var slab in elements.OfType<EbSlab>())
                {
                    var box = SlabBox(slab); if (box == null) continue;
                    string name = "SLAB-" + (++slabNo).ToString("D4");
                    int product = AddProduct("IFCSLAB", slab.UniqueId, name, "FloorSlab", AddBrepShape(box), ".FLOOR.");
                    productIds[slab.UniqueId] = product; contained.Add(product);
                    AddProperties(product, name, new Dictionary<string, object> { { "EasyBIM_UID", slab.UniqueId }, { "ElementCategory", "Slab" }, { "Thickness", slab.Thickness }, { "TopElevation", slab.Elevation }, { "ConcreteStrength", slab.MaterialStrength.ToString() } });
                    if (options.ExportMaterials) AssociateMaterial(product, "Concrete-" + slab.MaterialStrength);
                }

            if (options.ExportPlates)
                foreach (var plate in elements.Where(IsPlate))
                {
                    var plateShapes = PlateShapes(plate); if (plateShapes.Count == 0) continue;
                    string name = "PLATE-" + (++plateNo).ToString("D4");
                    int product = AddProduct("IFCPLATE", plate.UniqueId, name, plate.GetType().Name, AddMultiBrepShape(plateShapes), ".SHEET.");
                    productIds[plate.UniqueId] = product; contained.Add(product);
                    AddProperties(product, name, PlateProperties(plate));
                    if (options.ExportMaterials) AssociateMaterial(product, "Steel-Q235");
                }

            if (options.ExportOpenings && options.ExportWalls)
                foreach (var hole in holes)
                {
                    var host = FindHost(hole); if (host == null || !productIds.ContainsKey(host.UniqueId)) continue;
                    var box = OpeningBox(hole, host); if (box == null) continue;
                    string name = "OPENING-" + (++openingNo).ToString("D4");
                    // The receiving EasyBIM importer displays an opening Body as if it
                    // were a normal solid.  Keep the semantic opening and its corner
                    // data, but represent it by a reference point; the host wall body
                    // is already physically split around the opening.
                    P openingCenter = Average(box);
                    int product = AddProduct("IFCOPENINGELEMENT", hole.UniqueId, name, hole.IsDoor ? "DoorOpening" : "WindowOpening", AddPointShape(openingCenter), ".OPENING.");
                    // Opening features are reached through IfcRelVoidsElement.  Do not
                    // spatially contain them as ordinary building products, otherwise
                    // some importers display the cutter as a wall-like component.
                    var openingProps = new Dictionary<string, object> { { "EasyBIM_UID", hole.UniqueId }, { "HostWallUID", host.UniqueId }, { "OpeningType", hole.IsDoor ? "Door" : "Window" }, { "Width", hole.OpeningWidth }, { "Height", hole.OpeningHeight }, { "SillHeight", hole.SillHeight } };
                    for(int ci=0;ci<box.Length;ci++){openingProps["Corner"+(ci+1)+"X"]=box[ci].X;openingProps["Corner"+(ci+1)+"Y"]=box[ci].Y;openingProps["Corner"+(ci+1)+"Z"]=box[ci].Z;}
                    AddProperties(product, name, openingProps);
                    Add("IFCRELVOIDSELEMENT(" + Q(Gid("void:" + hole.UniqueId)) + ",#" + ownerHistory + ",$,$,#" + productIds[host.UniqueId] + ",#" + product + ")");
                }

            if (options.ExportBolts)
                foreach (var plate in elements.Where(IsPlate))
                {
                    int local = 0;
                    foreach (var bolt in GetBoltRecords(plate))
                    {
                        string key = plate.UniqueId + ":bolt:" + local++;
                        string name = "BOLT-" + (++boltNo).ToString("D4");
                        int product = AddFastenerProduct(key, name, bolt);
                        contained.Add(product);
                        double dia = GetDouble(plate, "BoltDiameter", 20.0);
                        AddProperties(product, name, new Dictionary<string, object> { { "ParentPlateUID", plate.UniqueId }, { "BoltSystemType", bolt.Type }, { "Representation", "PlacementOnly" }, { "NominalDiameter", dia }, { "NominalLength", bolt.Length }, { "X", bolt.Position.X }, { "Y", bolt.Position.Y }, { "Z", bolt.Position.Z }, { "AxisX", bolt.Axis.X }, { "AxisY", bolt.Axis.Y }, { "AxisZ", bolt.Axis.Z } });
                        if (options.ExportMaterials) AssociateMaterial(product, "Steel-Bolt");
                    }
                }

            if (contained.Count > 0) Add("IFCRELCONTAINEDINSPATIALSTRUCTURE(" + Q(Gid("containment")) + ",#" + ownerHistory + ",$,$,(" + Refs(contained) + "),#" + storey + ")");
            WriteFile(path);
            return new AnalysisIfcModelSummary { WallCount = wallNo, SlabCount = slabNo, PlateCount = plateNo, OpeningCount = openingNo, BoltCount = boltNo };
        }

        private void BuildHeader()
        {
            int person = Add("IFCPERSON($,'EasyBIM','Structural IFC Export',$,$,$,$,$)");
            int org = Add("IFCORGANIZATION($,'EasyBIM Structural Workflow',$,$,$)");
            int pao = Add("IFCPERSONANDORGANIZATION(#" + person + ",#" + org + ",$)");
            int app = Add("IFCAPPLICATION(#" + org + ",'1.0','EasyBIM Structural Analysis IFC','Axisnetextr')");
            ownerHistory = Add("IFCOWNERHISTORY(#" + pao + ",#" + app + ",$,.ADDED.,$,$,$," + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ")");
            int p0 = AddPoint(new P(0, 0, 0));
            int axis = Add("IFCAXIS2PLACEMENT3D(#" + p0 + ",$,$)");
            context = Add("IFCGEOMETRICREPRESENTATIONCONTEXT('Model','Model',3,1.E-05,#" + axis + ",$)");
            int unit = Add("IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.)");
            int units = Add("IFCUNITASSIGNMENT((#" + unit + "))");
            int project = Add("IFCPROJECT(" + Q(Gid("project")) + ",#" + ownerHistory + ",'EasyBIM Structural Analysis',$,$,$,$,(#" + context + "),#" + units + ")");
            originPlacement = AddPlacement();
            int site = Add("IFCSITE(" + Q(Gid("site")) + ",#" + ownerHistory + ",'Site',$,$,#" + originPlacement + ",$,$,.ELEMENT.,$,$,$,$,$)");
            int building = Add("IFCBUILDING(" + Q(Gid("building")) + ",#" + ownerHistory + ",'Building',$,$,#" + originPlacement + ",$,$,.ELEMENT.,$,$,$)");
            storey = Add("IFCBUILDINGSTOREY(" + Q(Gid("storey")) + ",#" + ownerHistory + ",'Structural Model',$,$,#" + originPlacement + ",$,$,.ELEMENT.,0.)");
            Add("IFCRELAGGREGATES(" + Q(Gid("agg:site")) + ",#" + ownerHistory + ",$,$,#" + project + ",(#" + site + "))");
            Add("IFCRELAGGREGATES(" + Q(Gid("agg:building")) + ",#" + ownerHistory + ",$,$,#" + site + ",(#" + building + "))");
            Add("IFCRELAGGREGATES(" + Q(Gid("agg:storey")) + ",#" + ownerHistory + ",$,$,#" + building + ",(#" + storey + "))");
        }

        private int AddProduct(string entity, string key, string name, string objectType, int shape, string predefined)
        {
            return Add(entity + "(" + Q(Gid(key)) + ",#" + ownerHistory + "," + Q(name) + ",$," + Q(objectType) + ",#" + originPlacement + ",#" + shape + ",$," + predefined + ")");
        }

        private int AddFastenerProduct(string key, string name, BoltRecord bolt)
        {
            // IFC4 keeps NominalDiameter and NominalLength on the occurrence for compatibility.
            // Use placement + properties without visible point geometry. Some importers
            // render an IFC point as a small cube, which looked like an unknown object
            // in the middle of slab connection plates.
            int placement = AddPlacement(bolt.Position, bolt.Axis);
            return Add("IFCMECHANICALFASTENER(" + Q(Gid(key)) + ",#" + ownerHistory + "," + Q(name) + ",$," + Q(bolt.Type) + ",#" + placement + ",$,$,$,$,.BOLT.)");
        }

        private int AddBrepShape(P[] pts)
        {
            return AddMultiBrepShape(new[] { pts });
        }

        private int AddMultiBrepShape(IEnumerable<P[]> solids)
        {
            var breps = new List<int>();
            foreach (var pts in solids)
            {
                if (pts == null || pts.Length < 8 || pts.Length % 2 != 0) continue;
                breps.Add(AddBrepItem(pts));
            }
            if (breps.Count == 0) throw new InvalidOperationException("构件没有可导出的封闭实体。");
            int rep = Add("IFCSHAPEREPRESENTATION(#" + context + ",'Body','Brep',(" + Refs(breps) + "))");
            return Add("IFCPRODUCTDEFINITIONSHAPE($,$,(#" + rep + "))");
        }

        private int AddBrepItem(P[] pts)
        {
            var pointIds = pts.Select(AddPoint).ToArray();
            int count = pts.Length / 2;
            var faces = new List<int[]>();
            faces.Add(Enumerable.Range(0, count).Reverse().ToArray());
            faces.Add(Enumerable.Range(count, count).ToArray());
            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                faces.Add(new[] { i, next, count + next, count + i });
            }
            var faceIds = new List<int>();
            foreach (var f in faces)
            {
                int loop = Add("IFCPOLYLOOP((" + string.Join(",", f.Select(i => "#" + pointIds[i])) + "))");
                int bound = Add("IFCFACEOUTERBOUND(#" + loop + ",.T.)");
                faceIds.Add(Add("IFCFACE((#" + bound + "))"));
            }
            int shell = Add("IFCCLOSEDSHELL((" + Refs(faceIds) + "))");
            return Add("IFCFACETEDBREP(#" + shell + ")");
        }

        private int AddPointShape(P p)
        {
            int point = AddPoint(p);
            int set = Add("IFCGEOMETRICSET((#" + point + "))");
            int rep = Add("IFCSHAPEREPRESENTATION(#" + context + ",'Reference','GeometricSet',(#" + set + "))");
            return Add("IFCPRODUCTDEFINITIONSHAPE($,$,(#" + rep + "))");
        }

        private void AddProperties(int product, string name, Dictionary<string, object> values)
        {
            var props = new List<int>();
            foreach (var pair in values)
            {
                string value;
                if (pair.Value is double || pair.Value is float || pair.Value is decimal)
                    value = "IFCREAL(" + F(Convert.ToDouble(pair.Value, CultureInfo.InvariantCulture)) + ")";
                else if (pair.Value is int) value = "IFCINTEGER(" + pair.Value + ")";
                else value = "IFCLABEL(" + Q(Convert.ToString(pair.Value, CultureInfo.InvariantCulture)) + ")";
                props.Add(Add("IFCPROPERTYSINGLEVALUE(" + Q(pair.Key) + ",$," + value + ",$)"));
            }
            int pset = Add("IFCPROPERTYSET(" + Q(Gid("pset:" + name)) + ",#" + ownerHistory + ",'Pset_EasyBIM_StructuralAnalysis',$,(" + Refs(props) + "))");
            Add("IFCRELDEFINESBYPROPERTIES(" + Q(Gid("props:" + name)) + ",#" + ownerHistory + ",$,$,(#" + product + "),#" + pset + ")");
        }

        private void AssociateMaterial(int product, string material)
        {
            int id;
            if (!materialIds.TryGetValue(material, out id)) { id = Add("IFCMATERIAL(" + Q(material) + ",$,$)"); materialIds[material] = id; }
            Add("IFCRELASSOCIATESMATERIAL(" + Q(Gid("mat:" + product)) + ",#" + ownerHistory + ",$,$,(#" + product + "),#" + id + ")");
        }

        private List<P[]> WallBoxes(EbWallPanel w, IList<EbWallHole> hostedHoles)
        {
            var result = new List<P[]>();
            if (w.ConPts == null || w.ConPts.Count < 2) return result;
            var a = w.ConPts[0]; var b = w.ConPts[1]; double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy); if (l < 1) return result;
            double ux = dx / l, uy = dy / l, nx = -uy * w.Thickness / 2.0, ny = ux * w.Thickness / 2.0;
            var ranges = new List<double[]>();
            foreach (var h in hostedHoles)
            {
                if (h.ConPts == null || h.ConPts.Count < 2) continue;
                double s0 = ((h.ConPts[0].X-a.X)*ux + (h.ConPts[0].Y-a.Y)*uy);
                double s1 = ((h.ConPts[1].X-a.X)*ux + (h.ConPts[1].Y-a.Y)*uy);
                if (s0 > s1) { double t=s0; s0=s1; s1=t; }
                double z0 = h.ConPts[0].Z + (h.IsDoor ? 0.0 : h.SillHeight);
                double z1 = z0 + h.OpeningHeight;
                s0=Math.Max(0,s0); s1=Math.Min(l,s1); z0=Math.Max(w.BotBaseElev,z0); z1=Math.Min(w.TopBaseElev,z1);
                if (s1-s0 > 1 && z1-z0 > 1) ranges.Add(new[]{s0,s1,z0,z1});
            }
            var sc = new List<double>{0,l}; var zc = new List<double>{w.BotBaseElev,w.TopBaseElev};
            foreach(var r in ranges){AddCut(sc,r[0]);AddCut(sc,r[1]);AddCut(zc,r[2]);AddCut(zc,r[3]);} sc.Sort(); zc.Sort();
            for(int zi=0;zi<zc.Count-1;zi++) for(int si=0;si<sc.Count-1;si++)
            {
                double sm=(sc[si]+sc[si+1])/2, zm=(zc[zi]+zc[zi+1])/2;
                if(ranges.Any(r=>sm>r[0]-0.1&&sm<r[1]+0.1&&zm>r[2]-0.1&&zm<r[3]+0.1)) continue;
                double s0=sc[si],s1=sc[si+1],z0=zc[zi],z1=zc[zi+1]; if(s1-s0<1||z1-z0<1)continue;
                result.Add(Prism(new[]{new P(a.X+ux*s0+nx,a.Y+uy*s0+ny,0),new P(a.X+ux*s1+nx,a.Y+uy*s1+ny,0),new P(a.X+ux*s1-nx,a.Y+uy*s1-ny,0),new P(a.X+ux*s0-nx,a.Y+uy*s0-ny,0)},z0,z1));
            }
            return result;
        }

        private P[] SlabBox(EbSlab s)
        {
            if (s.ConPts == null || s.ConPts.Count < 4) return null;
            return Prism(s.ConPts.Take(4).Select(p => new P(p.X, p.Y, 0)).ToArray(), s.Elevation - s.Thickness, s.Elevation);
        }

        private P[] OpeningBox(EbWallHole h, EbWallPanel w)
        {
            if (h.ConPts == null || h.ConPts.Count < 2) return null;
            var a = h.ConPts[0]; var b = h.ConPts[1]; double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy); if (l < 1) return null;
            double nx = -dy / l * (w.Thickness / 2.0 + 1), ny = dx / l * (w.Thickness / 2.0 + 1);
            double zb = h.ConPts[0].Z + (h.IsDoor ? 0.0 : h.SillHeight);
            return Prism(new[] { new P(a.X + nx, a.Y + ny, 0), new P(b.X + nx, b.Y + ny, 0), new P(b.X - nx, b.Y - ny, 0), new P(a.X - nx, a.Y - ny, 0) }, zb, Math.Min(w.TopBaseElev, zb + h.OpeningHeight));
        }

        private List<P[]> PlateShapes(DbElement e)
        {
            var result = new List<P[]>();
            if (e.ConPts == null || e.ConPts.Count < 1) return result;
            if (e is EbStraightPlate && e.ConPts.Count >= 3)
            {
                var sp=(EbStraightPlate)e; P c=Pt(e.ConPts[0]),u=UnitXY(Dir(e.ConPts[0],e.ConPts[1])),n=UnitXY(Dir(e.ConPts[0],e.ConPts[2]));
                P center=Add(c,Mul(n,sp.GrooveDepth-sp.PlateThickness/2.0));
                result.Add(OrientedBox(center,u,new P(0,0,1),n,sp.LeftW+sp.RightW,sp.PlateHeight,sp.PlateThickness)); return result;
            }
            if (e is EbSlabPlate && e.ConPts.Count >= 3)
            {
                var sp=(EbSlabPlate)e; P c=Pt(e.ConPts[0]),u=UnitXY(Dir(e.ConPts[0],e.ConPts[1])),v=new P(-u.Y,u.X,0); P n=e.ConPts[2].Z>e.ConPts[0].Z?new P(0,0,-1):new P(0,0,1);
                P center=Add(c,Mul(n,sp.GrooveDepth-sp.PlateThickness/2.0));
                result.Add(OrientedBox(center,u,v,n,sp.BaseHeight,2.0*sp.BaseWidth+sp.CenterGap,sp.PlateThickness)); return result;
            }
            if (e is EbCoverPlate && e.ConPts.Count >= 3)
            {
                var cp=(EbCoverPlate)e; P c=Pt(e.ConPts[0]),u=Dir(e.ConPts[0],e.ConPts[1]),n=Dir(e.ConPts[0],e.ConPts[2]); P v=Math.Abs(n.Z)<.01?new P(0,0,1):UnitXY(new P(-u.Y,u.X,0));
                P center=Add(c,Mul(n,cp.GrooveDepth-cp.PlateThickness/2.0));
                result.Add(OrientedBox(center,u,v,n,cp.PlateWidth,cp.LegLength,cp.PlateThickness)); return result;
            }
            if (e is EbLShapedPlate && e.ConPts.Count >= 5)
            {
                var lp=(EbLShapedPlate)e; P c=Pt(e.ConPts[0]); P d1=Dir(e.ConPts[0],e.ConPts[1]); P n1=Dir(e.ConPts[0],e.ConPts[2]); P d2=Dir(e.ConPts[0],e.ConPts[3]); P n2=Dir(e.ConPts[0],e.ConPts[4]);
                double off=lp.GrooveDepth-lp.PlateThickness/2.0;
                P p3=Intersect2D(Add(c,Mul(n1,lp.GrooveDepth)),d1,Add(c,Mul(n2,lp.GrooveDepth)),d2,c.Z);
                double start1=Dot(Sub(p3,c),d1),start2=Dot(Sub(p3,c),d2);
                result.Add(OrientedBox(Add(Add(c,Mul(d1,start1+lp.Leg1Length/2.0)),Mul(n1,off)),d1,new P(0,0,1),n1,lp.Leg1Length,lp.PlateHeight,lp.PlateThickness));
                result.Add(OrientedBox(Add(Add(c,Mul(d2,start2+lp.Leg2Length/2.0)),Mul(n2,off)),d2,new P(0,0,1),n2,lp.Leg2Length,lp.PlateHeight,lp.PlateThickness));
                return result;
            }
            if (e is EbVerticalLPlate && e.ConPts.Count >= 4)
            {
                var lp=(EbVerticalLPlate)e; P c=Pt(e.ConPts[0]); P u=Dir(e.ConPts[0],e.ConPts[1]); P nw=Dir(e.ConPts[0],e.ConPts[2]); P ns=Dir(e.ConPts[0],e.ConPts[3]); P vw=Mul(ns,-1), vs=Mul(nw,-1); double g=lp.GrooveDepth,t=lp.PlateThickness;
                if(lp.IsFlatPad)
                {
                    double off=g-t/2.0;
                    result.Add(OrientedBox(Add(Add(c,Mul(vs,lp.SlabLegLength/2.0)),Mul(ns,off)),u,vs,ns,lp.PlateWidth,lp.SlabLegLength,t));
                }
                else
                {
                    // Match EbVerticalLPlate.CalSolid: one continuous six-point L profile,
                    // extruded along the joint width.  Exporting two boxes leaves a seam
                    // (and can even create a gap) in receiving IFC applications.
                    P p1=Add(Add(c,Mul(nw,g)),Mul(ns,g));
                    P p2=Add(Add(c,Mul(vw,lp.WallLegLength)),Mul(nw,g));
                    P p3=Add(Add(c,Mul(vw,lp.WallLegLength)),Mul(nw,g-t));
                    P p4=Add(Add(c,Mul(nw,g-t)),Mul(ns,g-t));
                    P p5=Add(Add(c,Mul(vs,lp.SlabLegLength)),Mul(ns,g-t));
                    P p6=Add(Add(c,Mul(vs,lp.SlabLegLength)),Mul(ns,g));
                    result.Add(ExtrudedProfile(new[]{p1,p6,p5,p4,p3,p2},u,lp.PlateWidth));
                }
                return result;
            }
            var genericCenter = e.ConPts[0]; P genericU = new P(1, 0, 0), genericV = new P(0, 0, 1);
            if (e.ConPts.Count > 1) genericU = Unit(new P(e.ConPts[1].X - genericCenter.X, e.ConPts[1].Y - genericCenter.Y, e.ConPts[1].Z - genericCenter.Z));
            P genericN = e.ConPts.Count > 2 ? Unit(new P(e.ConPts[2].X - genericCenter.X, e.ConPts[2].Y - genericCenter.Y, e.ConPts[2].Z - genericCenter.Z)) : new P(0, 1, 0);
            genericV = Unit(Cross(genericN, genericU)); if (Length(genericV) < .5) genericV = new P(0, 0, 1);
            double width = Math.Max(20, GetDouble(e, "PlateWidth", GetDouble(e, "BaseWidth", 200) * 2));
            double height = Math.Max(20, GetDouble(e, "PlateHeight", GetDouble(e, "BaseHeight", GetDouble(e, "LegLength", 200))));
            double thick = Math.Max(1, GetDouble(e, "PlateThickness", 6));
            result.Add(OrientedBox(new P(genericCenter.X, genericCenter.Y, genericCenter.Z), genericU, genericV, genericN, width, height, thick)); return result;
        }

        private IEnumerable<BoltRecord> GetBoltRecords(DbElement e)
        {
            if (e.ConPts == null || e.ConPts.Count == 0) yield break;
            if (e is EbStraightPlate && e.ConPts.Count >= 3)
            {
                var sp=(EbStraightPlate)e; P c=Pt(e.ConPts[0]),d=UnitXY(Dir(e.ConPts[0],e.ConPts[1])),n=UnitXY(Dir(e.ConPts[0],e.ConPts[2])); double off=sp.GrooveDepth-sp.PlateThickness/2.0;
                double[] zs=sp.CustomZOffsets!=null&&sp.CustomZOffsets.Count>0?sp.CustomZOffsets.ToArray():new[]{-sp.PlateHeight*.25,sp.PlateHeight*.25};
                foreach(double x in new[]{-sp.LeftBolt,sp.RightBolt})foreach(double z in zs)yield return Bolt(Add(Add(c,Mul(d,x)),Add(Mul(n,off),new P(0,0,z))),n,400,"StraightPlateBolt");
                yield break;
            }
            if (e is EbLShapedPlate && e.ConPts.Count >= 5)
            {
                var lp=(EbLShapedPlate)e; P c=Pt(e.ConPts[0]); P d1=Dir(e.ConPts[0],e.ConPts[1]); P n1=Dir(e.ConPts[0],e.ConPts[2]); P d2=Dir(e.ConPts[0],e.ConPts[3]); P n2=Dir(e.ConPts[0],e.ConPts[4]); double off=lp.GrooveDepth-lp.PlateThickness/2.0;
                P p3=Intersect2D(Add(c,Mul(n1,lp.GrooveDepth)),d1,Add(c,Mul(n2,lp.GrooveDepth)),d2,c.Z);
                double end1=Dot(Sub(p3,c),d1)+lp.Leg1Length,end2=Dot(Sub(p3,c),d2)+lp.Leg2Length;
                foreach(var pair in new[]{new[]{d1,n1,new P(end1,0,0)},new[]{d2,n2,new P(end2,0,0)}})
                { P bc=Add(Add(c,Mul(pair[0],pair[2].X-40)),Mul(pair[1],off)); yield return Bolt(Add(bc,new P(0,0,-lp.PlateHeight*.25)),pair[1],400,"CornerLPlateBolt"); yield return Bolt(Add(bc,new P(0,0,lp.PlateHeight*.25)),pair[1],400,"CornerLPlateBolt"); }
                yield break;
            }
            if (e is EbSlabPlate && e.ConPts.Count >= 3)
            {
                var sp=(EbSlabPlate)e; P c=Pt(e.ConPts[0]),d=UnitXY(Dir(e.ConPts[0],e.ConPts[1])),cross=new P(-d.Y,d.X,0); P axis=e.ConPts[2].Z>e.ConPts[0].Z?new P(0,0,-1):new P(0,0,1);
                double y=sp.BaseHeight/2.0-sp.EdgeDist; double[] xs=sp.BoltNumPerSide==2?new[]{sp.CenterGap/2.0+sp.BaseWidth/2.0}:new[]{sp.CenterGap/2.0+sp.EdgeDist,sp.CenterGap/2.0+sp.BaseWidth-sp.EdgeDist};
                P mid=Add(c,Mul(axis,sp.GrooveDepth-sp.PlateThickness/2.0)); foreach(double sign in new[]{1.0,-1.0})foreach(double x in xs)foreach(double yy in new[]{y,-y})yield return Bolt(Add(Add(mid,Mul(cross,x*sign)),Mul(d,yy)),axis,Math.Max(sp.PlateThickness,sp.GrooveDepth),"SlabConnectionBolt");
                yield break;
            }
            if (e is EbCoverPlate && e.ConPts.Count >= 3)
            {
                var cp=(EbCoverPlate)e; P c=Pt(e.ConPts[0]),d=Dir(e.ConPts[0],e.ConPts[1]),n=Dir(e.ConPts[0],e.ConPts[2]); P perp=Math.Abs(n.Z)<.01?new P(0,0,1):UnitXY(new P(-d.Y,d.X,0)); double[] ys=cp.CustomZOffsets!=null&&cp.CustomZOffsets.Count>0?cp.CustomZOffsets.ToArray():new[]{cp.LegLength/2.0-cp.EdgeDist,-(cp.LegLength/2.0-cp.EdgeDist)}; P mid=Add(c,Mul(n,cp.GrooveDepth-cp.PlateThickness/2.0));
                foreach(double x in new[]{-(cp.PlateWidth/2.0-cp.EdgeDist),cp.PlateWidth/2.0-cp.EdgeDist})foreach(double y in ys)yield return Bolt(Add(Add(mid,Mul(d,x)),Mul(perp,y)),n,cp.BoltHoleDepth,"CoverPlateBolt");
                yield break;
            }
            if (e is EbVerticalLPlate && e.ConPts.Count >= 4)
            {
                var lp=(EbVerticalLPlate)e; P c=Pt(e.ConPts[0]); P u=Dir(e.ConPts[0],e.ConPts[1]); P nw=Dir(e.ConPts[0],e.ConPts[2]); P ns=Dir(e.ConPts[0],e.ConPts[3]); P vw=Mul(ns,-1),vs=Mul(nw,-1); double off=lp.GrooveDepth-lp.PlateThickness/2.0;
                foreach(double x in new[]{-(lp.PlateWidth/2-lp.EdgeDist),lp.PlateWidth/2-lp.EdgeDist})
                {
                    if(!lp.IsFlatPad) foreach(double y in new[]{lp.EdgeDist,lp.WallLegLength-lp.EdgeDist}) yield return Bolt(Add(Add(Add(c,Mul(u,x)),Mul(vw,y)),Mul(nw,off)),nw,lp.BoltHoleDepth,"WallSlabLPlateWallBolt");
                    foreach(double y in new[]{lp.EdgeDist,lp.SlabLegLength-lp.EdgeDist}) yield return Bolt(Add(Add(Add(c,Mul(u,x)),Mul(vs,y)),Mul(ns,off)),ns,lp.BoltHoleDepth,lp.IsFlatPad?"FlatPadBolt":"WallSlabLPlateSlabBolt");
                }
                yield break;
            }
        }

        private int BoltPointsForPlate(DbElement e)
        {
            return GetBoltRecords(e).Count();
        }

        private EbWallPanel FindHost(EbWallHole h)
        {
            if (h == null || h.ConPts == null || h.ConPts.Count < 2) return null;
            double hz=h.ConPts[0].Z, mx=(h.ConPts[0].X+h.ConPts[1].X)/2.0, my=(h.ConPts[0].Y+h.ConPts[1].Y)/2.0;
            double hdx=h.ConPts[1].X-h.ConPts[0].X,hdy=h.ConPts[1].Y-h.ConPts[0].Y,hl=Math.Sqrt(hdx*hdx+hdy*hdy);
            EbWallPanel best=null; double bestScore=double.MaxValue;
            foreach(var w in walls)
            {
                if(w.ConPts==null||w.ConPts.Count<2||hz<w.BotBaseElev-100||hz>w.TopBaseElev+100)continue;
                var a=w.ConPts[0];var b=w.ConPts[1];double dx=b.X-a.X,dy=b.Y-a.Y,l2=dx*dx+dy*dy;if(l2<1)continue;
                double t=((mx-a.X)*dx+(my-a.Y)*dy)/l2,tc=Math.Max(0,Math.Min(1,t));double px=a.X+tc*dx,py=a.Y+tc*dy;double dist=Math.Sqrt((mx-px)*(mx-px)+(my-py)*(my-py));
                double wl=Math.Sqrt(l2),parallel=hl<1?1:Math.Abs(hdx*dy-hdy*dx)/(hl*wl); double score=Math.Abs(w.BotBaseElev-hz)*10+dist+parallel*10000+(t<0||t>1?5000:0);
                if(score<bestScore){bestScore=score;best=w;}
            }
            return bestScore <= 6500 ? best : null;
        }

        private static bool IsPlate(DbElement e) { return e is EbStraightPlate || e is EbLShapedPlate || e is EbSlabPlate || e is EbCoverPlate || e is EbVerticalLPlate; }
        private static Dictionary<string, object> PlateProperties(DbElement e)
        {
            return new Dictionary<string, object> { { "EasyBIM_UID", e.UniqueId }, { "ElementCategory", "ConnectionPlate" }, { "EasyBIMType", e.GetType().Name }, { "PlateThickness", GetDouble(e, "PlateThickness", 6) }, { "BoltDiameter", GetDouble(e, "BoltDiameter", 20) } };
        }
        private static double GetDouble(object value, string property, double fallback) { var p = value.GetType().GetProperty(property); if (p == null) return fallback; try { return Convert.ToDouble(p.GetValue(value, null), CultureInfo.InvariantCulture); } catch { return fallback; } }
        private static void AddCut(List<double> values,double value){if(!values.Any(x=>Math.Abs(x-value)<0.01))values.Add(value);}
        private static P Pt(DbPt p){return new P(p.X,p.Y,p.Z);}
        private static P Dir(DbPt a,DbPt b){return Unit(new P(b.X-a.X,b.Y-a.Y,b.Z-a.Z));}
        private static P UnitXY(P p){return Unit(new P(p.X,p.Y,0));}
        private static P Sub(P a,P b){return new P(a.X-b.X,a.Y-b.Y,a.Z-b.Z);}
        private static double Dot(P a,P b){return a.X*b.X+a.Y*b.Y+a.Z*b.Z;}
        private static P Intersect2D(P p1,P d1,P p2,P d2,double z){double det=d1.X*d2.Y-d1.Y*d2.X;if(Math.Abs(det)<.0001)return new P(p1.X,p1.Y,z);double t=((p2.X-p1.X)*d2.Y-(p2.Y-p1.Y)*d2.X)/det;return new P(p1.X+t*d1.X,p1.Y+t*d1.Y,z);}
        private static P Average(P[] pts){double x=0,y=0,z=0;foreach(var p in pts){x+=p.X;y+=p.Y;z+=p.Z;}return pts.Length==0?new P(0,0,0):new P(x/pts.Length,y/pts.Length,z/pts.Length);}
        private static BoltRecord Bolt(P position,P axis,double length,string type){return new BoltRecord{Position=position,Axis=Unit(axis),Length=length,Type=type};}
        private int AddPlacement() { int p = AddPoint(new P(0, 0, 0)); int a = Add("IFCAXIS2PLACEMENT3D(#" + p + ",$,$)"); return Add("IFCLOCALPLACEMENT($,#" + a + ")"); }
        private int AddPlacement(P location, P axis)
        {
            int p=AddPoint(location); P a=Unit(axis); int d=Add("IFCDIRECTION(("+F(a.X)+","+F(a.Y)+","+F(a.Z)+"))");
            int placement=Add("IFCAXIS2PLACEMENT3D(#"+p+",#"+d+",$)"); return Add("IFCLOCALPLACEMENT($,#"+placement+")");
        }
        private int AddPoint(P p) { return Add("IFCCARTESIANPOINT((" + F(p.X) + "," + F(p.Y) + "," + F(p.Z) + "))"); }
        private int Add(string body) { int id = nextId++; data.Add("#" + id + "=" + body + ";"); return id; }
        private static string Refs(IEnumerable<int> ids) { return string.Join(",", ids.Select(i => "#" + i)); }
        private static string F(double d) { return d.ToString("0.########", CultureInfo.InvariantCulture); }
        private static string Q(string s) { return "'" + Escape(s ?? "") + "'"; }
        private static string Escape(string s)
        {
            var b = new StringBuilder(); foreach (char c in s) { if (c == '\'') b.Append("''"); else if (c >= 32 && c <= 126) b.Append(c); else b.Append("\\X2\\").Append(((int)c).ToString("X4")).Append("\\X0\\"); } return b.ToString();
        }
        private static string Gid(string key)
        {
            byte[] hash; using (var md5 = MD5.Create()) hash = md5.ComputeHash(Encoding.UTF8.GetBytes("EasyBIM.StructuralIFC:" + key));
            // IFC uses a 22-character compression of a 128-bit GUID.  Encoding the
            // deterministic hash this way also guarantees the required 0..3 prefix.
            uint a = BitConverter.ToUInt32(hash, 0);
            uint[] n = {
                a / 16777216u, a % 16777216u,
                (uint)(BitConverter.ToUInt16(hash, 4) * 256 + hash[6]),
                (uint)(hash[7] * 65536 + hash[8] * 256 + hash[9]),
                (uint)(hash[10] * 65536 + hash[11] * 256 + hash[12]),
                (uint)(hash[13] * 65536 + hash[14] * 256 + hash[15])
            };
            return Encode64(n[0], 2) + Encode64(n[1], 4) + Encode64(n[2], 4) + Encode64(n[3], 4) + Encode64(n[4], 4) + Encode64(n[5], 4);
        }
        private static string Encode64(uint value, int width)
        {
            const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";
            char[] result = new char[width];
            for (int i = width - 1; i >= 0; i--) { result[i] = alphabet[(int)(value % 64)]; value /= 64; }
            return new string(result);
        }
        private static P[] Prism(P[] q, double z0, double z1) { if (q.Length < 4) return null; return new[] { new P(q[0].X, q[0].Y, z0), new P(q[1].X, q[1].Y, z0), new P(q[2].X, q[2].Y, z0), new P(q[3].X, q[3].Y, z0), new P(q[0].X, q[0].Y, z1), new P(q[1].X, q[1].Y, z1), new P(q[2].X, q[2].Y, z1), new P(q[3].X, q[3].Y, z1) }; }
        private static P[] OrientedBox(P c, P u, P v, P n, double w, double h, double t) { u = Mul(Unit(u), w / 2); v = Mul(Unit(v), h / 2); n = Mul(Unit(n), t / 2); return new[] { Add(Add(Add(c, Mul(u,-1)), Mul(v,-1)), Mul(n,-1)), Add(Add(Add(c,u),Mul(v,-1)),Mul(n,-1)), Add(Add(Add(c,u),v),Mul(n,-1)), Add(Add(Add(c,Mul(u,-1)),v),Mul(n,-1)), Add(Add(Add(c,Mul(u,-1)),Mul(v,-1)),n), Add(Add(Add(c,u),Mul(v,-1)),n), Add(Add(Add(c,u),v),n), Add(Add(Add(c,Mul(u,-1)),v),n) }; }
        private static P[] ExtrudedProfile(P[] profile, P axis, double width)
        {
            P half=Mul(Unit(axis),width/2.0); var points=new List<P>(profile.Length*2);
            foreach(P p in profile) points.Add(Add(p,Mul(half,-1)));
            foreach(P p in profile) points.Add(Add(p,half));
            return points.ToArray();
        }
        private static P Add(P a, P b) { return new P(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        private static P Mul(P a, double k) { return new P(a.X * k, a.Y * k, a.Z * k); }
        private static P Cross(P a, P b) { return new P(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X); }
        private static double Length(P a) { return Math.Sqrt(a.X*a.X+a.Y*a.Y+a.Z*a.Z); }
        private static P Unit(P a) { double l=Length(a); return l < 1e-8 ? new P(1,0,0) : Mul(a,1/l); }
        private void WriteFile(string path)
        {
            var b = new StringBuilder(); b.AppendLine("ISO-10303-21;").AppendLine("HEADER;").AppendLine("FILE_DESCRIPTION(('EasyBIM structural analysis exchange'),'2;1');").AppendLine("FILE_NAME('" + Escape(Path.GetFileName(path)) + "','" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") + "',('EasyBIM'),('EasyBIM'),'Axisnetextr','EasyBIM','');").AppendLine("FILE_SCHEMA(('IFC4'));").AppendLine("ENDSEC;").AppendLine("DATA;"); foreach (string line in data) b.AppendLine(line); b.AppendLine("ENDSEC;").AppendLine("END-ISO-10303-21;"); File.WriteAllText(path, b.ToString(), new UTF8Encoding(false));
        }
        private struct P { public double X,Y,Z; public P(double x,double y,double z){X=x;Y=y;Z=z;} }
        private struct BoltRecord { public P Position,Axis; public double Length; public string Type; }
    }

    internal sealed class Cmd_13_AnalysisIfcExport
    {
        public Result Execute(ExternalCommandData commandData)
        {
            try
            {
                var exporter = new AnalysisIfcExporter(commandData.Document);
                var summary = exporter.Inspect();
                AnalysisIfcExportOptions options = null;
                string filePath = null;
                bool confirmed = false;

                // EasyBIM may invoke external commands from an MTA worker.  Every WPF
                // object, including SaveFileDialog, must therefore be created and used
                // on the host UI thread.
                commandData.UI.RunInMainThread(() =>
                {
                    var dialog = new AnalysisIfcExportWindow(summary);
                    if (System.Windows.Application.Current != null)
                        dialog.Owner = System.Windows.Application.Current.MainWindow;
                    commandData.UI.ShowWindow(dialog, true);
                    confirmed = dialog.IsConfirmed;
                    if (confirmed) { options = dialog.Options; filePath = dialog.FilePath; }
                });

                if (!confirmed || options == null || string.IsNullOrWhiteSpace(filePath)) return Result.Cancelled;
                var result = exporter.Export(filePath, options);
                commandData.UI.WriteCmdLine("结构分析 IFC 已导出：" + filePath + "；墙板 " + result.WallCount + "，楼板 " + result.SlabCount + "，钢板 " + result.PlateCount + "，洞口 " + result.OpeningCount + "，螺栓点 " + result.BoltCount + "。", null, null, false);
                return Result.Succeeded;
            }
            catch (Exception ex) { commandData.UI.ShowMessageDialog("结构分析 IFC 导出失败：\n" + ex.Message); return Result.Failed; }
        }
    }
}
