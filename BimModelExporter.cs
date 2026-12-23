using EBAPI.Core;
using GuiDB;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Media3D;

namespace Axisnetextr
{
    public class BimModelExporter
    {
        public List<float> Vertices = new List<float>();
        public List<int> Triangles = new List<int>();
        public int ElementCount;

        public void ExportFromDocument(Document doc)
        {
            if(doc==null)throw new ArgumentNullException(nameof(doc));
            Export(doc.ApiElements==null?Enumerable.Empty<DbElement>():doc.ApiElements.OfType<DbElement>());
        }

        internal void Export(IEnumerable<DbElement> source)
        {
            Vertices.Clear(); Triangles.Clear(); ElementCount=0;
            foreach(var element in source.Where(e=>e is EbWallPanel||e is EbSlab)
                .GroupBy(e=>e.UniqueId).Select(g=>g.First()))
            {
                foreach(var loops in AnalysisIfcExporter.NativeFaceLoops(element))
                {
                    var rings=loops.Select(r=>r.Select(p=>new Point3D(p.X,p.Y,p.Z)).ToList()).ToList();
                    SurfacePolygon.Append(rings,Vertices,Triangles);
                }
                ElementCount++;
            }
        }
    }
}
