using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media.Media3D;

namespace Axisnetextr
{
    // Read the Body representation of a structural product. Never mix in an
    // opening's subtraction geometry, placement markers or diagram axes.
    public class IfcGeometryParser
    {
        public List<float> Vertices = new List<float>();
        public List<int> Triangles = new List<int>();
        public int ElementCount;
        public string UnitNote { get; private set; }

        private sealed class Entity
        {
            internal string Type;
            internal string[] Args;
        }
        private readonly Dictionary<string,Entity> entities=new Dictionary<string,Entity>();
        private static readonly HashSet<string> Products=new HashSet<string> {
            "IFCWALL","IFCWALLSTANDARDCASE","IFCSLAB","IFCSLABSTANDARDCASE","IFCCOLUMN","IFCBEAM","IFCPLATE"
        };
        private double scale;
        private CancellationToken cancel;
        private static readonly Regex Record=new Regex(
            @"#(\d+)\s*=\s*([A-Za-z0-9_]+)\s*\(((?:[^;']|'(?:[^']|'')*')*)\)\s*;",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(10));

        public bool LoadIfc(string filePath,int maxFaces=100000)=>LoadIfc(filePath,maxFaces,CancellationToken.None);

        public bool LoadIfc(string filePath,int maxFaces,CancellationToken token)
        {
            if(maxFaces<=0)throw new ArgumentOutOfRangeException(nameof(maxFaces));
            cancel=token;
            cancel.ThrowIfCancellationRequested();
            Vertices.Clear();Triangles.Clear();entities.Clear();ElementCount=0;UnitNote=null;
            try
            {
                foreach(Match m in Record.Matches(File.ReadAllText(filePath)))
                {
                    cancel.ThrowIfCancellationRequested();
                    entities.Add("#"+m.Groups[1].Value,new Entity {
                        Type=m.Groups[2].Value.ToUpperInvariant(),Args=Split(m.Groups[3].Value)
                    });
                }
                scale=LengthFactor();
                var voidHosts=new HashSet<string>();
                foreach(var relation in entities.Values.Where(e=>e.Type=="IFCRELVOIDSELEMENT"&&e.Args.Length>=6))
                {
                    if(!entities.TryGetValue(relation.Args[5],out Entity hole)||hole.Args.Length<7||hole.Args[6]=="$")continue;
                    if(BodyItems(hole.Args[6]).Any())voidHosts.Add(relation.Args[4]);
                }
                foreach(var pair in entities.Where(kv=>Products.Contains(kv.Value.Type)))
                {
                    cancel.ThrowIfCancellationRequested();
                    var product=pair.Value.Args;
                    if(product.Length<7||product[6]=="$")continue;
                    if(voidHosts.Contains(pair.Key))
                        throw new InvalidDataException("IFC 含独立扣洞体，请使用已扣洞的实体模型或三角网格。");
                    var items=BodyItems(product[6]).ToList();
                    if(items.Count==0)continue;
                    var transform=Placement(product[5],new HashSet<string>());
                    foreach(var item in items)
                    {
                        var geometry=Get(item);
                        if(geometry.Type=="IFCFACETEDBREP")Brep(geometry,transform);
                        else if(geometry.Type=="IFCEXTRUDEDAREASOLID")Extrude(geometry,transform);
                        else throw new InvalidDataException("IFC 实体类型未支持 "+geometry.Type+"，请改用三角网格。");
                        if(Triangles.Count/3>maxFaces)throw new InvalidDataException("参考面数量超过读取上限。");
                    }
                    ElementCount++;
                }
                return Triangles.Count>0;
            }
            catch
            {
                Vertices.Clear();Triangles.Clear();ElementCount=0;
                throw;
            }
            finally {entities.Clear();}
        }

        private static string[] Split(string text)
        {
            var args=new List<string>();
            int start=0,depth=0;
            bool inString=false;
            for(int i=0;i<text.Length;i++)
            {
                char c=text[i];
                if(c=='\'')inString=!inString;
                else if(inString)continue;
                else if(c=='(')depth++;
                else if(c==')')depth--;
                else if(c==','&&depth==0){args.Add(text.Substring(start,i-start).Trim());start=i+1;}
            }
            if(start<text.Length)args.Add(text.Substring(start).Trim());
            return args.ToArray();
        }

        private static string[] Tuple(string s)
        {
            if(s.Length<2||s[0]!='('||s[s.Length-1]!=')')throw new InvalidDataException("IFC 坐标或引用表不完整。");
            return Split(s.Substring(1,s.Length-2));
        }
        private static double Num(string s)
        {
            if(!double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out double n)||
                double.IsInfinity(n)||double.IsNaN(n))throw new InvalidDataException("IFC 数值无效。");
            return n;
        }
        private Entity Get(string id,params string[] types)
        {
            if(!entities.TryGetValue(id,out Entity e)||types.Length>0&&!types.Contains(e.Type))
                throw new InvalidDataException("无法读取 IFC 几何引用 "+id+"。");
            return e;
        }
        private double LengthFactor()
        {
            var units=entities.Values.Where(e=>e.Type=="IFCSIUNIT"&&e.Args.Length>3&&e.Args[1]==".LENGTHUNIT.").ToList();
            var project=entities.Values.FirstOrDefault(e=>e.Type=="IFCPROJECT");
            if(project!=null&&project.Args.Length>=9&&project.Args[8]!="$")
            {
                var assignment=Get(project.Args[8],"IFCUNITASSIGNMENT");
                units=Tuple(assignment.Args[0]).Select(id=>Get(id))
                    .Where(e=>e.Args.Length>1&&e.Args[1]==".LENGTHUNIT.").ToList();
            }
            if(units.Count==0){UnitNote="未声明长度单位，按毫米读取";return 1;}
            if(units.Count==1&&units[0].Type=="IFCSIUNIT"&&units[0].Args[3]==".METRE.")
            {
                switch(units[0].Args[2])
                {
                    case ".MILLI.":UnitNote="毫米";return 1;
                    case ".CENTI.":UnitNote="厘米转毫米";return 10;
                    case "$":UnitNote="米转毫米";return 1000;
                }
            }
            throw new InvalidDataException("无法确定 IFC 长度单位，请按毫米导出。");
        }
        private IEnumerable<string> BodyItems(string id)
        {
            foreach(string shape in Tuple(Get(id,"IFCPRODUCTDEFINITIONSHAPE","IFCPRODUCTREPRESENTATION").Args[2]))
            {
                var rep=Get(shape);
                if(rep.Type!="IFCSHAPEREPRESENTATION"||!string.Equals(rep.Args[1],"'Body'",StringComparison.OrdinalIgnoreCase))continue;
                foreach(string item in Tuple(rep.Args[3]))yield return item;
            }
        }
        private Point3D Point(string id)
        {
            var p=Tuple(Get(id,"IFCCARTESIANPOINT").Args[0]);
            return new Point3D(Num(p[0])*scale,Num(p[1])*scale,p.Length>2?Num(p[2])*scale:0);
        }
        private static Vector3D Unit(Vector3D d)
        {
            if(!(d.LengthSquared>0))throw new InvalidDataException("IFC 局部坐标系退化。");
            d.Normalize();return d;
        }
        private Vector3D Direction(string id)
        {
            var d=Tuple(Get(id,"IFCDIRECTION").Args[0]);
            return Unit(new Vector3D(Num(d[0]),Num(d[1]),d.Length>2?Num(d[2]):0));
        }
        private Matrix3D Axis(string id)
        {
            if(id=="$")return Matrix3D.Identity;
            var a=Get(id,"IFCAXIS2PLACEMENT3D","IFCAXIS2PLACEMENT2D");
            Point3D p=Point(a.Args[0]);
            bool spatial=a.Type=="IFCAXIS2PLACEMENT3D";
            Vector3D z=spatial&&a.Args[1]!="$"?Direction(a.Args[1]):new Vector3D(0,0,1);
            string refId=a.Args[spatial?2:1];
            Vector3D refX=refId!="$"?Direction(refId):
                Math.Abs(z.X)>0.999999?new Vector3D(0,1,0):new Vector3D(1,0,0);
            Vector3D y=Unit(Vector3D.CrossProduct(z,refX)),x=Unit(Vector3D.CrossProduct(y,z));
            return new Matrix3D(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,p.X,p.Y,p.Z,1);
        }
        private Matrix3D Placement(string id,HashSet<string> visited)
        {
            if(id=="$")return Matrix3D.Identity;
            if(visited.Count>128||!visited.Add(id))throw new InvalidDataException("IFC 局部坐标引用存在循环。");
            var e=Get(id,"IFCLOCALPLACEMENT");
            return Axis(e.Args[1])*Placement(e.Args[0],visited);
        }

        private void Brep(Entity item,Matrix3D placement)
        {
            foreach(string face in Tuple(Get(item.Args[0],"IFCCLOSEDSHELL").Args[0]))
            {
                cancel.ThrowIfCancellationRequested();
                var rings=new List<List<Point3D>>();
                foreach(string id in Tuple(Get(face,"IFCFACE").Args[0]))
                {
                    var bound=Get(id,"IFCFACEOUTERBOUND","IFCFACEBOUND");
                    var ring=Tuple(Get(bound.Args[0],"IFCPOLYLOOP").Args[0]).Select(k=>placement.Transform(Point(k))).ToList();
                    if(bound.Type=="IFCFACEOUTERBOUND")rings.Insert(0,ring);else rings.Add(ring);
                }
                SurfacePolygon.Append(rings,Vertices,Triangles);
            }
        }

        private void Extrude(Entity item,Matrix3D placement)
        {
            var profile=Get(item.Args[0]);
            Matrix3D world=Axis(item.Args[1])*placement;
            double depth=Num(item.Args[3])*scale;
            if(!(depth>0))throw new InvalidDataException("IFC 拉伸深度无效。");
            Vector3D vector=world.Transform(Direction(item.Args[2])*depth);
            var rings=new List<List<Point3D>>();
            if(profile.Type=="IFCRECTANGLEPROFILEDEF"||profile.Type=="IFCCIRCLEPROFILEDEF")
            {
                var local=Axis(profile.Args[2])*world;
                double a=Num(profile.Args[3])*scale;
                var ring=new List<Point3D>();
                if(profile.Type=="IFCRECTANGLEPROFILEDEF")
                {
                    double b=Num(profile.Args[4])*scale;
                    foreach(int sign in new[]{-1,1})
                    {
                        ring.Add(local.Transform(new Point3D(sign*a/2,sign*b/2,0)));
                        ring.Add(local.Transform(new Point3D(-sign*a/2,sign*b/2,0)));
                    }
                }
                else
                {
                    for(int i=0;i<128;i++)
                    {
                        double theta=i*Math.PI/64;
                        ring.Add(local.Transform(new Point3D(a*Math.Cos(theta),a*Math.Sin(theta),0)));
                    }
                }
                rings.Add(ring);
            }
            else if(profile.Type=="IFCARBITRARYCLOSEDPROFILEDEF"||profile.Type=="IFCARBITRARYPROFILEDEFWITHVOIDS")
            {
                var paths=new List<string>{profile.Args[2]};
                if(profile.Type=="IFCARBITRARYPROFILEDEFWITHVOIDS")paths.AddRange(Tuple(profile.Args[3]));
                foreach(var path in paths)
                {
                    var ring=Tuple(Get(path,"IFCPOLYLINE").Args[0]).Select(id=>world.Transform(Point(id))).ToList();
                    if(ring.Count>1&&ring[ring.Count-1]==ring[0])ring.RemoveAt(ring.Count-1);
                    rings.Add(ring);
                }
            }
            else throw new InvalidDataException("未支持 IFC 截面 "+profile.Type+"，请改用三角网格。");
            SurfacePolygon.Append(rings,Vertices,Triangles);
            SurfacePolygon.Append(rings.Select(r=>r.Select(p=>p+vector).ToList()).ToList(),Vertices,Triangles);
            foreach(var ring in rings)
            for(int i=0;i<ring.Count;i++)
            {
                var a=ring[i];var b=ring[(i+1)%ring.Count];
                if(a!=b)SurfacePolygon.Append(new List<List<Point3D>>{new List<Point3D>{a,b,b+vector,a+vector}},Vertices,Triangles);
            }
        }
    }
}
