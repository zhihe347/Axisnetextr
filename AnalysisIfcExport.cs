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
        public bool GroupByStorey = true;
    }

    public sealed class AnalysisIfcModelSummary
    {
        public int WallCount, SlabCount, PlateCount, OpeningCount, BoltCount, OrphanOpeningCount;
        public int StoreyCount, UnassignedCount;
        public readonly List<string> OpeningIssues = new List<string>();
        public int TotalCount { get { return WallCount + SlabCount + PlateCount + OpeningCount + BoltCount; } }
    }

    public sealed partial class AnalysisIfcExporter
    {
        private readonly Document document;
        private readonly List<DbElement> elements;
        private readonly List<EbWallPanel> walls;
        private readonly List<EbWallHole> holes;
        private int nextId = 1;
        private readonly List<string> data = new List<string>();
        private readonly Dictionary<string, int> materialIds = new Dictionary<string, int>();
        private readonly Dictionary<string, int> productIds = new Dictionary<string, int>();
        private int ownerHistory, context, building, originPlacement;

        public AnalysisIfcExporter(Document doc)
            : this(doc.ApiElements == null ? Enumerable.Empty<DbElement>() : doc.ApiElements.OfType<DbElement>())
        {
            document = doc;
            CaptureSpatialContext(doc);
        }

        internal AnalysisIfcExporter(IEnumerable<DbElement> sourceElements)
        {
            elements = sourceElements.GroupBy(e => e.UniqueId).Select(g => g.First()).ToList();
            walls = elements.OfType<EbWallPanel>().ToList();
            holes = elements.OfType<EbWallHole>().ToList();
            projectScope = "snapshot:" + Gid(string.Join("|", elements.Where(e => !(e is EbWallHole))
                .Select(e => e.UniqueId).OrderBy(id => id, StringComparer.Ordinal)));
        }

        public AnalysisIfcModelSummary Inspect()
        {
            var s = new AnalysisIfcModelSummary();
            s.WallCount = walls.Count; s.SlabCount = elements.OfType<EbSlab>().Count();
            s.PlateCount = elements.Count(IsPlate);
            s.StoreyCount = elementLevels.Values.Select(f => f.Id).Distinct().Count();
            s.UnassignedCount = elements.Count(e => (e is EbWallPanel || e is EbSlab || IsPlate(e)) && !elementLevels.ContainsKey(e.UniqueId));
            foreach (var h in holes)
            {
                if (FindHost(h, out var reason) == null) RecordMissingHost(s, h, reason);
                else s.OpeningCount++;
            }
            s.BoltCount = elements.Where(IsPlate).Sum(BoltPointsForPlate);
            return s;
        }

        public AnalysisIfcModelSummary Export(string path, AnalysisIfcExportOptions options)
        {
            nextId = 1; data.Clear(); materialIds.Clear(); productIds.Clear();
            productKeys.Clear();
            var result = new AnalysisIfcModelSummary();
            BuildHeader();
            var contained = new Dictionary<int, string>();
            int wallNo = 0, slabNo = 0, plateNo = 0, openingNo = 0, boltNo = 0;

            if (options.ExportWalls)
                foreach (var wall in walls)
                {
                    int shape = AddNativeSolidShape(wall);
                    string name = "WALL-" + (++wallNo).ToString("D4");
                    int product = AddProduct("IFCWALL", wall.UniqueId, name, "ShearWall", shape, ".NOTDEFINED.");
                    productIds[wall.UniqueId] = product; contained.Add(product, wall.UniqueId);
                    AddProperties(product, name, new Dictionary<string, object> { { "EasyBIM_UID", wall.UniqueId }, { "ElementCategory", "WallPanel" }, { "Thickness", wall.Thickness }, { "BottomElevation", wall.BotBaseElev }, { "TopElevation", wall.TopBaseElev }, { "ConcreteStrength", wall.MaterialStrength.ToString() } });
                    AddProperties(product, name + ":construction", new Dictionary<string, object> {
                        { "GeometrySource", "EasyBIM final solid" }, { "HasNotch", wall.HasNotch.ToString() },
                        { "NotchSide", wall.NotchSide.ToString() }, { "LapWidth", wall.LapWidth }, { "LapDepth", wall.LapDepth },
                        { "HasRabbet", wall.HasRabbet.ToString() }, { "RabbetTopWidth", wall.RabbetTopWidth },
                        { "RabbetBottomWidth", wall.RabbetBottomWidth }, { "RabbetDepth", wall.RabbetDepth },
                        { "HasBottomRabbet", wall.HasBottomRabbet.ToString() }, { "BottomRabbetTopWidth", wall.BottomRabbetTopWidth },
                        { "BottomRabbetBottomWidth", wall.BottomRabbetBottomWidth }, { "BottomRabbetDepth", wall.BottomRabbetDepth },
                        { "HasParapetWall", wall.HasParapetWall.ToString() }, { "ParapetWallHeight", wall.ParapetWallHeight },
                        { "TopStartOffset", wall.TopStartOffset }, { "TopEndOffset", wall.TopEndOffset },
                        { "BotStartOffset", wall.BotStartOffset }, { "BotEndOffset", wall.BotEndOffset }
                    }, "Pset_EasyBIM_Construction");
                    if (options.ExportMaterials) AssociateMaterial(product, "Concrete-" + wall.MaterialStrength);
                }

            if (options.ExportSlabs)
                foreach (var slab in elements.OfType<EbSlab>())
                {
                    int shape = AddNativeSolidShape(slab);
                    string name = "SLAB-" + (++slabNo).ToString("D4");
                    int product = AddProduct("IFCSLAB", slab.UniqueId, name, "FloorSlab", shape, ".FLOOR.");
                    productIds[slab.UniqueId] = product; contained.Add(product, slab.UniqueId);
                    AddProperties(product, name, new Dictionary<string, object> { { "EasyBIM_UID", slab.UniqueId }, { "ElementCategory", "Slab" }, { "Thickness", slab.Thickness }, { "TopElevation", slab.Elevation }, { "ConcreteStrength", slab.MaterialStrength.ToString() } });
                    if (options.ExportMaterials) AssociateMaterial(product, "Concrete-" + slab.MaterialStrength);
                }

            if (options.ExportPlates)
                foreach (var plate in elements.Where(IsPlate))
                {
                    int shape = AddNativeSolidShape(plate);
                    string name = "PLATE-" + (++plateNo).ToString("D4");
                    int product = AddProduct("IFCPLATE", plate.UniqueId, name, plate.GetType().Name, shape, ".SHEET.");
                    productIds[plate.UniqueId] = product; contained.Add(product, plate.UniqueId);
                    AddProperties(product, name, PlateProperties(plate));
                    if (options.ExportMaterials) AssociateMaterial(product, "Steel-Q235");
                }

            if (options.ExportOpenings && options.ExportWalls)
                foreach (var hole in holes)
                {
                    var host = FindHost(hole, out var reason);
                    if (host == null || !productIds.ContainsKey(host.UniqueId))
                    {
                        RecordMissingHost(result, hole, reason ?? "宿主墙未导出");
                        continue;
                    }
                    var box = OpeningBox(hole, host);
                    if (box == null) { RecordMissingHost(result, hole, "洞口几何无效"); continue; }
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
                    Add("IFCRELVOIDSELEMENT(" + Q(SpatialId("void:" + hole.UniqueId)) + ",#" + ownerHistory + ",$,$,#" + productIds[host.UniqueId] + ",#" + product + ")");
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
                        contained.Add(product, plate.UniqueId);
                        double dia = GetDouble(plate, "BoltDiameter", 20.0);
                        AddProperties(product, name, new Dictionary<string, object> { { "ParentPlateUID", plate.UniqueId }, { "BoltSystemType", bolt.Type }, { "Representation", "PlacementOnly" }, { "NominalDiameter", dia }, { "NominalLength", bolt.Length }, { "X", bolt.Position.X }, { "Y", bolt.Position.Y }, { "Z", bolt.Position.Z }, { "AxisX", bolt.Axis.X }, { "AxisY", bolt.Axis.Y }, { "AxisZ", bolt.Axis.Z } });
                        if (options.ExportMaterials) AssociateMaterial(product, "Steel-Bolt");
                    }
                }

            AddSpatialGroups(contained, options.GroupByStorey, result);
            WriteFile(path);
            result.WallCount = wallNo;
            result.SlabCount = slabNo;
            result.PlateCount = plateNo;
            result.OpeningCount = openingNo;
            result.BoltCount = boltNo;
            return result;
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
            int project = Add("IFCPROJECT(" + Q(SpatialId("project")) + ",#" + ownerHistory + ",'EasyBIM Structural Analysis',$,$,$,$,(#" + context + "),#" + units + ")");
            originPlacement = AddPlacement();
            int site = Add("IFCSITE(" + Q(SpatialId("site")) + ",#" + ownerHistory + ",'Site',$,$,#" + originPlacement + ",$,$,.ELEMENT.,$,$,$,$,$)");
            building = Add("IFCBUILDING(" + Q(SpatialId("building")) + ",#" + ownerHistory + ",'Building',$,$,#" + originPlacement + ",$,$,.ELEMENT.,$,$,$)");
            Add("IFCRELAGGREGATES(" + Q(SpatialId("agg:site")) + ",#" + ownerHistory + ",$,$,#" + project + ",(#" + site + "))");
            Add("IFCRELAGGREGATES(" + Q(SpatialId("agg:building")) + ",#" + ownerHistory + ",$,$,#" + site + ",(#" + building + "))");
        }

        private int AddProduct(string entity, string key, string name, string objectType, int shape, string predefined)
        {
            int product = Add(entity + "(" + Q(Gid(key)) + ",#" + ownerHistory + "," + Q(name) + ",$," + Q(objectType) + ",#" + originPlacement + ",#" + shape + ",$," + predefined + ")");
            productKeys[product] = key;
            return product;
        }

        private int AddFastenerProduct(string key, string name, BoltRecord bolt)
        {
            // IFC4 keeps NominalDiameter and NominalLength on the occurrence for compatibility.
            // Use placement + properties without visible point geometry. Some importers
            // render an IFC point as a small cube, which looked like an unknown object
            // in the middle of slab connection plates.
            int placement = AddPlacement(bolt.Position, bolt.Axis);
            int product = Add("IFCMECHANICALFASTENER(" + Q(Gid(key)) + ",#" + ownerHistory + "," + Q(name) + ",$," + Q(bolt.Type) + ",#" + placement + ",$,$,$,$,.BOLT.)");
            productKeys[product] = key;
            return product;
        }

        private int AddBrepShape(P[] pts)
        {
            return AddMultiBrepShape(new[] { pts });
        }

        // Read the same post-boolean solid that EasyBIM displays. No box fallback:
        // doing so would silently erase laps, rabbets, parapets and recesses.
        internal static IEnumerable<List<List<DbPt>>> NativeFaceLoops(DbElement element)
        {
            var solid = element.GetSoftSolid();
            if (solid == null || solid.IsEmpty())
            {
                element.CalSolid();
                solid = element.GetSoftSolid();
            }
            if (solid == null || solid.IsEmpty())
                throw new InvalidOperationException("构件没有可导出的最终实体：" + element.UniqueId);
            var nativeFaces = solid.GetAllTriFace();
            if (nativeFaces == null || nativeFaces.Count == 0)
                throw new InvalidOperationException("无法读取构件实体边界面：" + element.UniqueId);

            foreach (var face in nativeFaces)
            {
                var loops = face.Loops;
                if (loops == null || loops.Count == 0)
                    loops = new List<List<DbPt>> { face.Loop };
                yield return loops;
            }
        }

        private int AddNativeSolidShape(DbElement element)
        {
            var points = new Dictionary<string,int>(StringComparer.Ordinal);
            var faceIds = new List<int>();
            var faceVertices = new List<HashSet<int>>();
            foreach (var loops in NativeFaceLoops(element))
            {
                var bounds = new List<int>();
                var used = new HashSet<int>();
                foreach (var loop in loops)
                {
                    if (loop == null) throw new InvalidOperationException("实体面边界为空：" + element.UniqueId);
                    var ids = new List<int>();
                    foreach (var point in loop)
                    {
                        if (point == null || double.IsNaN(point.X) || double.IsNaN(point.Y) || double.IsNaN(point.Z)
                            || double.IsInfinity(point.X) || double.IsInfinity(point.Y) || double.IsInfinity(point.Z))
                            throw new InvalidOperationException("实体面坐标无效：" + element.UniqueId);
                        string key = F(point.X) + "," + F(point.Y) + "," + F(point.Z);
                        int id;
                        if (!points.TryGetValue(key, out id)) { id = AddPoint(Pt(point)); points.Add(key,id); }
                        if (ids.Count == 0 || ids[ids.Count-1] != id) ids.Add(id);
                    }
                    if (ids.Count > 1 && ids[0] == ids[ids.Count-1]) ids.RemoveAt(ids.Count-1);
                    if (ids.Distinct().Count() < 3)
                        throw new InvalidOperationException("实体面边界退化：" + element.UniqueId);
                    used.UnionWith(ids);
                    int polygon = Add("IFCPOLYLOOP((" + Refs(ids) + "))");
                    bounds.Add(Add((bounds.Count == 0 ? "IFCFACEOUTERBOUND" : "IFCFACEBOUND") + "(#" + polygon + ",.T.)"));
                }
                faceIds.Add(Add("IFCFACE((" + Refs(bounds) + "))"));
                faceVertices.Add(used);
            }
            // Boolean results may have multiple disconnected pieces. Each connected
            // boundary gets its own closed shell, all under the original IFC product.
            var owners = new Dictionary<int,List<int>>();
            for (int i=0;i<faceVertices.Count;i++) foreach (int point in faceVertices[i])
            {
                List<int> rows;
                if (!owners.TryGetValue(point,out rows)) { rows=new List<int>(); owners.Add(point,rows); }
                rows.Add(i);
            }
            var seen = new HashSet<int>(); var breps = new List<int>();
            for (int seed=0;seed<faceIds.Count;seed++)
            {
                if (!seen.Add(seed)) continue;
                var pending=new Queue<int>(); pending.Enqueue(seed); var group=new List<int>();
                while (pending.Count>0)
                {
                    int index=pending.Dequeue(); group.Add(faceIds[index]);
                    foreach (int point in faceVertices[index]) foreach (int neighbour in owners[point])
                        if (seen.Add(neighbour)) pending.Enqueue(neighbour);
                }
                int shell=Add("IFCCLOSEDSHELL(("+Refs(group)+"))");
                breps.Add(Add("IFCFACETEDBREP(#"+shell+")"));
            }
            int representation=Add("IFCSHAPEREPRESENTATION(#"+context+",'Body','Brep',("+Refs(breps)+"))");
            return Add("IFCPRODUCTDEFINITIONSHAPE($,$,(#"+representation+"))");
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

        private void AddProperties(int product, string name, Dictionary<string, object> values, string propertySetName = "Pset_EasyBIM_StructuralAnalysis")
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
            string identity = productKeys[product] + "|" + propertySetName;
            int pset = Add("IFCPROPERTYSET(" + Q(SpatialId("pset:" + identity)) + ",#" + ownerHistory + "," + Q(propertySetName) + ",$,(" + Refs(props) + "))");
            Add("IFCRELDEFINESBYPROPERTIES(" + Q(SpatialId("props:" + identity)) + ",#" + ownerHistory + ",$,$,(#" + product + "),#" + pset + ")");
        }

        private void AssociateMaterial(int product, string material)
        {
            int id;
            if (!materialIds.TryGetValue(material, out id)) { id = Add("IFCMATERIAL(" + Q(material) + ",$,$)"); materialIds[material] = id; }
            Add("IFCRELASSOCIATESMATERIAL(" + Q(SpatialId("mat:" + productKeys[product])) + ",#" + ownerHistory + ",$,$,(#" + product + "),#" + id + ")");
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
            return Prism(new[] { new P(a.X + nx, a.Y + ny, 0), new P(b.X + nx, b.Y + ny, 0), new P(b.X - nx, b.Y - ny, 0), new P(a.X - nx, a.Y - ny, 0) }, zb, zb + h.OpeningHeight);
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

        private static IEnumerable<BoltRecord> GetBoltRecords(DbElement e)
        {
            if (e.ConPts == null || e.ConPts.Count == 0) yield break;
            if (e is EbStraightPlate && e.ConPts.Count >= 3)
            {
                var sp=(EbStraightPlate)e; P c=Pt(e.ConPts[0]),d=UnitXY(Dir(e.ConPts[0],e.ConPts[1])),n=UnitXY(Dir(e.ConPts[0],e.ConPts[2])); double off=sp.GrooveDepth-sp.PlateThickness/2.0;
                double length = sp.ThroughWallThickness > 0 ? sp.ThroughWallThickness : 400;
                foreach (double z in sp.GetBoltZOffsets(false))
                    yield return Bolt(Add(Add(c, Mul(d, -sp.LeftBolt)), Add(Mul(n, off), new P(0, 0, z))), n, length, "StraightPlateBolt");
                foreach (double z in sp.GetBoltZOffsets(true))
                    yield return Bolt(Add(Add(c, Mul(d, sp.RightBolt)), Add(Mul(n, off), new P(0, 0, z))), n, length, "StraightPlateBolt");
                yield break;
            }
            if (e is EbLShapedPlate && e.ConPts.Count >= 5)
            {
                var lp=(EbLShapedPlate)e; P c=Pt(e.ConPts[0]); P d1=Dir(e.ConPts[0],e.ConPts[1]); P n1=Dir(e.ConPts[0],e.ConPts[2]); P d2=Dir(e.ConPts[0],e.ConPts[3]); P n2=Dir(e.ConPts[0],e.ConPts[4]); double off=lp.GrooveDepth-lp.PlateThickness/2.0;
                P p3=Intersect2D(Add(c,Mul(n1,lp.GrooveDepth)),d1,Add(c,Mul(n2,lp.GrooveDepth)),d2,c.Z);
                double end1=Dot(Sub(p3,c),d1)+lp.Leg1Length,end2=Dot(Sub(p3,c),d2)+lp.Leg2Length;
                foreach(var pair in new[]{new[]{d1,n1,new P(end1,0,0)},new[]{d2,n2,new P(end2,0,0)}})
                { P bc=Add(Add(c,Mul(pair[0],pair[2].X-EbLShapedPlate.BoltEndDistance)),Mul(pair[1],off)); yield return Bolt(Add(bc,new P(0,0,-lp.PlateHeight*.25)),pair[1],400,"CornerLPlateBolt"); yield return Bolt(Add(bc,new P(0,0,lp.PlateHeight*.25)),pair[1],400,"CornerLPlateBolt"); }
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

        internal static int BoltPointsForPlate(DbElement e)
        {
            return GetBoltRecords(e).Count();
        }

        // The two centres of a through bolt are different points on one 3-D axis.
        // The tolerance here is for numerical coincidence, not a fabrication allowance.
        private static bool OppositeHoles(BoltRecord a, BoltRecord b)
        {
            if (Math.Abs(Dot(a.Axis, b.Axis) + 1) > 1e-8) return false;
            P delta = Sub(b.Position, a.Position);
            double length = Dot(delta, a.Axis);
            if (length <= 0.0001) return false;
            P offset = Sub(delta, Mul(a.Axis, length));
            return Dot(offset, offset) <= 0.001 * 0.001;
        }

        // For a tee, only the holes in the backing plate belong to this comparison.
        // The other two legs are paired across the branch of the same tee.
        // 用板面到孔底的真实切削长度核对对穿。两板的孔心重合在一条线上仍可能留下混凝土夹层。
        private static double Reach(DbElement part)
        {
            if (part is EbCoverPlate c) return c.BoltHoleDepth-c.GrooveDepth+c.PlateThickness/2;
            if (part is EbVerticalLPlate l) return l.BoltHoleDepth-l.GrooveDepth+l.PlateThickness/2;
            if (part is EbStraightPlate s)
                return (s.ThroughWallThickness>s.GrooveDepth?s.ThroughWallThickness-s.GrooveDepth+1:400)+s.PlateThickness/2;
            if (part is EbLShapedPlate corner) return 400+corner.PlateThickness/2;
            // 楼板拼缝板按被切楼板实厚生成贯通切体。
            return double.PositiveInfinity;
        }
        internal static void CheckSection(double thickness, double depth, double diameter, double extension)
        {
            if (!(thickness>0 && depth>=thickness && diameter>0 && extension>=0) ||
                new[]{thickness,depth,diameter,extension}.Any(double.IsInfinity))
                throw new InvalidOperationException("请核对板厚、槽深、孔径和槽边距。槽深不能小于钢板厚度。");
        }

        internal static void CheckWallSeat(DbElement plate,EbWallPanel wall)
        {
            if (wall==null || wall.ConPts.Count<2) throw new InvalidOperationException("找不到连接对应的墙板。");
            var a=Pt(wall.ConPts[0]);
            var b=Pt(wall.ConPts[wall.ConPts.Count-2]);
            var direction=UnitXY(Sub(b,a));
            double length=Dot(Sub(b,a),direction);
            var normal=new P(-direction.Y,direction.X,0);
            double radius=GetDouble(plate,"BoltDiameter",0)/2;
            double depth=GetDouble(plate,"GrooveDepth",0);
            double offset=depth-GetDouble(plate,"PlateThickness",0)/2;
            double bottom=wall.BotBaseElev+wall.BotStartOffset;
            double top=wall.TopBaseElev+wall.TopStartOffset;
            if(plate is EbCoverPlate cap)
            {
                double z=plate.ConPts[0].Z;
                if(z-cap.LegLength/2<bottom-.01 || z+cap.LegLength/2>top+(wall.HasParapetWall?wall.ParapetWallHeight:0)+.01)
                    throw new InvalidOperationException($"外侧盖板越过墙板顶面或底面。盖板中心标高 {z:0.##} mm。");
            }
            foreach (var h in GetBoltRecords(plate).Where(h=>Math.Abs(h.Axis.Z)<.001))
            {
                var p=Sub(h.Position,Mul(h.Axis,offset));
                double along=Dot(Sub(p,a),direction), distance=Dot(Sub(p,a),normal);
                double sign=Dot(h.Axis,normal);
                double half=wall.Thickness/2;
                if(wall.HasNotch && p.Z+radius>top-wall.LapDepth+.001 &&
                    ((sign<0)==(wall.NotchSide==NotchSideType.左侧))) half-=wall.LapWidth;
                double margin=radius;
                if(plate is EbCoverPlate c) margin=Math.Max(margin,c.EdgeDist);
                if(plate is EbVerticalLPlate l) margin=Math.Max(margin,l.EdgeDist);
                if (Math.Abs(Math.Abs(sign)-1)>.000001 || Math.Abs(distance+sign*half)>.01 ||
                    along<margin-.01 || along>length-margin+.01 || p.Z-radius<bottom-.01 ||
                    p.Z+radius>top+(wall.HasParapetWall?wall.ParapetWallHeight:0)+.01)
                    throw new InvalidOperationException($"孔位（{p.X:0.##}, {p.Y:0.##}, {p.Z:0.##}）mm 超出墙板或钢板未贴合墙面。请核对墙厚、墙端和支承标高。");
            }
        }

        // 旧模型里普通角板和楼板拼缝板不一定保存了构件编号。每个孔单独还原至
        // 未切削的板面，避免同一轴线穿过多道墙、多个楼层时连到另一组孔。
        private static string BoreHost(DbElement part, BoltRecord hole, HashSet<string> known,
            IEnumerable<EbWallPanel> walls, IEnumerable<EbSlab> slabs)
        {
            if (walls == null || slabs == null) return null;
            const double tol = .01;
            double offset = GetDouble(part, "GrooveDepth", 0) - GetDouble(part, "PlateThickness", 0) / 2;
            var face = Sub(hole.Position, Mul(hole.Axis, offset));
            bool Eligible(string id) => known == null || known.Count == 0 || known.Contains(id);
            bool OnWall(EbWallPanel wall)
            {
                if (!Eligible(wall.UniqueId) || wall.ConPts.Count < 3) return false;
                var a = Pt(wall.ConPts[0]);
                var edge = Sub(Pt(wall.ConPts[wall.ConPts.Count-2]), a);
                var line = UnitXY(edge);
                var normal = new P(-line.Y, line.X, 0);
                double sign = Dot(hole.Axis, normal);
                double along = Dot(Sub(face, a), line);
                double top = wall.TopBaseElev + wall.TopStartOffset;
                if (Math.Abs(Math.Abs(sign)-1) > .000001 || along < -tol || along > Dot(edge, line) + tol ||
                    face.Z < wall.BotBaseElev + wall.BotStartOffset - tol ||
                    face.Z > top + (wall.HasParapetWall ? wall.ParapetWallHeight : 0) + tol) return false;
                double half = wall.Thickness / 2;
                if (wall.HasNotch && face.Z > top-wall.LapDepth+tol &&
                    ((sign < 0) == (wall.NotchSide == NotchSideType.左侧))) half -= wall.LapWidth;
                return Math.Abs(Dot(Sub(face, a), normal) + sign * half) <= tol;
            }
            bool OnSlab(EbSlab slab)
            {
                if (!Eligible(slab.UniqueId) || slab.ConPts.Count < 4) return false;
                double z = slab.Elevation - (hole.Axis.Z > 0 ? slab.Thickness : 0);
                if (Math.Abs(face.Z-z) > tol) return false;
                bool inside = false;
                for (int i = 0; i < 4; ++i)
                {
                    var a = slab.ConPts[i];
                    var b = slab.ConPts[(i+1)%4];
                    if ((a.Y > face.Y) != (b.Y > face.Y) &&
                        face.X < a.X + (b.X-a.X) * (face.Y-a.Y) / (b.Y-a.Y)) inside = !inside;
                }
                return inside;
            }
            var hosts = Math.Abs(hole.Axis.Z) > .999999
                ? slabs.Where(OnSlab).Select(s => s.UniqueId)
                : walls.Where(OnWall).Select(w => w.UniqueId);
            var ids = hosts.Take(2).ToArray();
            if (ids.Length != 1)
                throw new InvalidOperationException($"孔位（{face.X:0.###}, {face.Y:0.###}, {face.Z:0.###}）mm " +
                    (ids.Length == 0 ? "未贴合墙板或楼板表面。" : "对应多块重叠构件。"));
            return ids[0];
        }

        internal static void RequirePairs(IEnumerable<DbElement> elements, DbElement requiredPlate = null,
            bool slabSideOnly = false)
        {
            CheckPairs(elements, requiredPlate, slabSideOnly, null);
        }

        internal static int CheckPairs(IEnumerable<DbElement> elements, DbElement requiredPlate,
            bool slabSideOnly, Func<DbElement,HashSet<string>> ownerOf,
            IEnumerable<EbWallPanel> walls = null, IEnumerable<EbSlab> slabs = null)
        {
            var parts=elements.ToArray();
            var owners=ownerOf==null ? null : parts.ToDictionary(p=>p.UniqueId,ownerOf);
            bool SameHost(DbElement a,DbElement b)
            {
                if(owners==null)return true;
                var left=owners[a.UniqueId];
                var right=owners[b.UniqueId];
                return left.Count==0 || right.Count==0 || left.Overlaps(right);
            }
            var holes = parts.SelectMany(part => GetBoltRecords(part).Select(h => new
            {
                Part = part, Hole = h, Diameter = GetDouble(part, "BoltDiameter", double.NaN),
                Host = BoreHost(part, h, owners?[part.UniqueId], walls, slabs)
            })).Where(h => !slabSideOnly || Math.Abs(h.Hole.Axis.Z) > 0.999999).ToList();
            if (holes.Count == 0) throw new InvalidOperationException("连接组缺少孔位。");
            foreach (var a in holes)
            {
                if (requiredPlate != null && requiredPlate != a.Part) continue;
                var paired = holes.Where(b => a.Part != b.Part && a.Diameter == b.Diameter && a.Host == b.Host &&
                    OppositeHoles(a.Hole, b.Hole) && SameHost(a.Part,b.Part)).ToList();
                int matches = paired.Count;
                if (matches == 1)
                {
                    var b=paired[0];
                    double gap=Length(Sub(b.Hole.Position,a.Hole.Position))-Reach(a.Part)-Reach(b.Part);
                    if (double.IsNaN(gap) || gap>.001)
                        throw new InvalidOperationException($"孔位（{a.Hole.Position.X:0.##}, {a.Hole.Position.Y:0.##}, {a.Hole.Position.Z:0.##}）mm 两端孔深不足，尚差 {gap:0.###} mm 才能贯通。");
                    continue;
                }
                var p = a.Hole.Position;
                throw new InvalidOperationException(string.Format(
                    "孔心（{0:0.###}, {1:0.###}, {2:0.###}）mm {3}。请核对配对钢板、孔径和孔距。",
                    p.X, p.Y, p.Z, matches == 0 ? "没有同轴对孔" : "重复配对"));
            }
            return requiredPlate==null?holes.Count/2:holes.Count(h=>h.Part==requiredPlate);
        }

        internal static bool BackingAlreadyPaired(EbStraightPlate plate, IEnumerable<EbLShapedPlate> nearby)
        {
            if (CompleteConnectionOwnership.Owners(plate)==null || !string.IsNullOrEmpty(plate.LayoutAssemblyId) ||
                plate.Suppress2D || plate.ThroughWallThickness <= 0 || plate.CustomRightZOffsets?.Count != 2 ||
                plate.CustomZOffsets?.Count != 2 || plate.ConPts.Count < 3) return false;
            var angles = nearby.Where(a => a.ConPts.Count >= 5 && a.BoltDiameter == plate.BoltDiameter &&
                Math.Abs(a.PlateThickness-plate.PlateThickness)<.001 && Math.Abs(a.GrooveDepth-plate.GrooveDepth)<.001 &&
                Math.Abs(a.ConPts[0].Z - plate.ConPts[0].Z) < (a.PlateHeight + plate.PlateHeight) / 2)
                .SelectMany(GetBoltRecords).ToArray();
            var holes = GetBoltRecords(plate).ToArray();
            return holes.Length == 4 && holes.All(h => angles.Any(front =>
                OppositeHoles(h, front) && Length(Sub(front.Position,h.Position)) <= plate.ThroughWallThickness + 0.01 &&
                angles.Any(back => OppositeHoles(front, back) && Length(Sub(h.Position,back.Position)) < 0.01)));
        }

        internal static int ThroughBoltPairCount(IEnumerable<DbElement> plates,
            IReadOnlyDictionary<string, string[]> owners)
        {
            var holes = plates.SelectMany(plate => GetBoltRecords(plate).Select(hole => new
            {
                PlateId = plate.UniqueId, Group = Convert.ToString(plate.GetType().GetProperty("LayoutAssemblyId")?.GetValue(plate,null)), Hole = hole, Diameter = GetDouble(plate, "BoltDiameter", double.NaN),
                Owners = owners[plate.UniqueId]
            })).ToArray();
            var paired = new bool[holes.Length];
            int count = 0;
            for (int i = 0; i < holes.Length; i++)
            for (int j = i + 1; j < holes.Length; j++)
            {
                var a = holes[i];
                var b = holes[j];
                if (a.PlateId == b.PlateId || a.Diameter != b.Diameter ||
                    (!string.IsNullOrEmpty(a.Group) && !string.IsNullOrEmpty(b.Group) && a.Group != b.Group) ||
                    !a.Owners.Intersect(b.Owners).Any() || !OppositeHoles(a.Hole, b.Hole)) continue;
                if (paired[i] || paired[j])
                    throw new InvalidOperationException("同一钢板孔位存在多个对穿匹配，无法确定螺栓工程量。");
                paired[i] = paired[j] = true;
                count++;
            }
            return count;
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
            int p=AddPoint(location);
            P a=Unit(axis);
            // IFC requires Axis and RefDirection together. Pick a perpendicular reference
            // even for a horizontal bolt, or a right-handed default for the building axes.
            if (a.X == 0 && a.Y == 0 && a.Z == 1)
            {
                int aligned=Add("IFCAXIS2PLACEMENT3D(#"+p+",$,$)");
                return Add("IFCLOCALPLACEMENT($,#"+aligned+")");
            }
            P x=Unit(Cross(Math.Abs(a.Z)<0.9 ? new P(0,0,1) : new P(0,1,0),a));
            int Direction(P v)=>Add("IFCDIRECTION(("+F(v.X)+","+F(v.Y)+","+F(v.Z)+"))");
            int placement=Add("IFCAXIS2PLACEMENT3D(#"+p+",#"+Direction(a)+",#"+Direction(x)+")");
            return Add("IFCLOCALPLACEMENT($,#"+placement+")");
        }
        private int AddPoint(P p) { return Add("IFCCARTESIANPOINT((" + F(p.X) + "," + F(p.Y) + "," + F(p.Z) + "))"); }
        private int Add(string body) { int id = nextId++; data.Add("#" + id + "=" + body + ";"); return id; }
        private static string Refs(IEnumerable<int> ids) { return string.Join(",", ids.Select(i => "#" + i)); }
        private static string F(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) throw new InvalidOperationException("IFC 坐标或尺寸不是有限数值。");
            string value = d.ToString("0.########", CultureInfo.InvariantCulture);
            // STEP REAL requires a decimal point even for integral millimetres.
            return value.IndexOf('.') < 0 ? value + "." : value;
        }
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

    [CommandType("Complex", "结构模型 IFC 导出")]
    public sealed class Cmd_13_AnalysisIfcExport : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            try
            {
                AnalysisIfcModelSummary result = null;
                commandData.UI.RunInMainThread(() =>
                {
                    var exporter = new AnalysisIfcExporter(commandData.Document);
                    var dialog = new AnalysisIfcExportWindow(exporter.Inspect());
                    if (System.Windows.Application.Current != null)
                        dialog.Owner = System.Windows.Application.Current.MainWindow;
                    commandData.UI.ShowWindow(dialog, true);
                    if (!dialog.IsConfirmed || dialog.Options == null || string.IsNullOrWhiteSpace(dialog.FilePath)) return;
                    result = exporter.Export(dialog.FilePath, dialog.Options);
                    string note = result.OrphanOpeningCount == 0 ? "" : "，未关联洞口 " + result.OrphanOpeningCount;
                    if (result.UnassignedCount > 0) note += "，楼层待核 " + result.UnassignedCount;
                    commandData.UI.WriteCmdLine("结构分析 IFC 已导出 " + dialog.FilePath + "。墙板 " + result.WallCount +
                        "，楼板 " + result.SlabCount + "，钢板 " + result.PlateCount + "，洞口 " + result.OpeningCount +
                        "，螺栓点 " + result.BoltCount + note + "。", null, null, false);
                });
                if (result == null) return Result.Cancelled;
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                commandData.UI.RunInMainThread(() => commandData.UI.ShowMessageDialog("结构分析 IFC 导出失败。\n" + ex.Message));
                return Result.Failed;
            }
        }
    }
}
