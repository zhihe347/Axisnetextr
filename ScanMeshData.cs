using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media.Media3D;

namespace Axisnetextr
{
    // All coordinates remain in the source units until the comparison is run.
    public class ScanMeshData
    {
        public List<float> Vertices = new List<float>();
        public List<int> Triangles = new List<int>();
        public int OriginalPointCount;
        public int SimplifiedPointCount;
        public double BBoxMinX, BBoxMaxX, BBoxMinY, BBoxMaxY, BBoxMinZ, BBoxMaxZ;

        public bool LoadFile(string filePath, int maxPoints = 100000)
            => LoadFile(filePath, maxPoints, CancellationToken.None);

        public bool LoadFile(string filePath, int maxPoints, CancellationToken token)
        {
            Reset();
            if(maxPoints<1) throw new ArgumentOutOfRangeException(nameof(maxPoints));
            token.ThrowIfCancellationRequested();
            try
            {
                switch(Path.GetExtension(filePath).ToLowerInvariant())
                {
                    case ".pj3": LoadPj3(filePath,maxPoints,token); break;
                    case ".stl": LoadStl(filePath,maxPoints,token); break;
                    case ".obj": LoadObj(filePath,maxPoints,token); break;
                    default: return false;
                }
                SimplifiedPointCount=Triangles.Count==0 ? Vertices.Count/3 : Triangles.Count/3;
                return SimplifiedPointCount>0;
            }
            catch { Reset(); throw; }
        }

        private void Reset()
        {
            Vertices.Clear(); Triangles.Clear();
            OriginalPointCount=SimplifiedPointCount=0;
            BBoxMinX=BBoxMaxX=BBoxMinY=BBoxMaxY=BBoxMinZ=BBoxMaxZ=0;
        }

        // Uniform by record number, including the last record where possible.
        private static IEnumerable<int> Samples(int count,int maximum)
        {
            int n=Math.Min(count,maximum);
            if(n==1){yield return 0;yield break;}
            for(int i=0;i<n;i++)yield return (int)((long)i*(count-1)/(n-1));
        }
        private static bool Finite(float x)=>!float.IsInfinity(x)&&!float.IsNaN(x);
        private void AddPoint(float x,float y,float z,bool index=false)
        {
            if(!Finite(x)||!Finite(y)||!Finite(z))throw new InvalidDataException("文件包含无效的顶点坐标。");
            if(Vertices.Count==0)
            { BBoxMinX=BBoxMaxX=x; BBoxMinY=BBoxMaxY=y; BBoxMinZ=BBoxMaxZ=z; }
            else
            {
                BBoxMinX=Math.Min(BBoxMinX,x); BBoxMaxX=Math.Max(BBoxMaxX,x);
                BBoxMinY=Math.Min(BBoxMinY,y); BBoxMaxY=Math.Max(BBoxMaxY,y);
                BBoxMinZ=Math.Min(BBoxMinZ,z); BBoxMaxZ=Math.Max(BBoxMaxZ,z);
            }
            if(index)Triangles.Add(Vertices.Count/3);
            Vertices.Add(x); Vertices.Add(y); Vertices.Add(z);
        }

        private void LoadPj3(string filePath,int maximum,CancellationToken token)
        {
            using(var stream=File.OpenRead(filePath))
            using(var reader=new BinaryReader(stream))
            {
                // The two scanner layouts used here have a BF AF 6F 5F marker,
                // little-endian record count and 28 or 40 bytes per record.
                uint marker=0;
                while(stream.Position<stream.Length)
                {
                    if((stream.Position&65535)==0)token.ThrowIfCancellationRequested();
                    marker=(marker<<8)|reader.ReadByte();
                    if(marker==0xBFAF6F5F)break;
                }
                if(marker!=0xBFAF6F5F || stream.Length-stream.Position<4)return;
                int count=reader.ReadInt32();
                long start=stream.Position,length=stream.Length-start;
                int stride;
                if(count>0 && (length==28L*count || length==40L*count))stride=(int)(length/count);
                else if((length%28==0)!=(length%40==0))stride=length%28==0?28:40;
                else if(count>0 && length>=28L*count && length<28L*count+28)stride=28;
                else if(count>0 && length>=40L*count && length<40L*count+40)stride=40;
                else throw new InvalidDataException("无法识别 PJ3 记录长度，请导出 STL 或 OBJ。");
                OriginalPointCount=checked((int)(length/stride));
                foreach(int i in Samples(OriginalPointCount,maximum))
                {
                    token.ThrowIfCancellationRequested();
                    stream.Position=start+(long)i*stride;
                    float x=reader.ReadSingle(),y=reader.ReadSingle(),z=reader.ReadSingle();
                    if(Finite(x)&&Finite(y)&&Finite(z))AddPoint(x,y,z);
                }
            }
        }

        private static float Number(string value)
        {
            if(!float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float n)||!Finite(n))
                throw new InvalidDataException("顶点坐标无法识别。");
            return n;
        }
        private static string[] Fields(string line)=>line.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
        private void LoadStl(string filePath,int maximum,CancellationToken token)
        {
            using(var stream=File.OpenRead(filePath))
            using(var reader=new BinaryReader(stream))
            {
                if(stream.Length>=84)
                {
                    stream.Position=80;
                    int count=reader.ReadInt32();
                    // Binary headers are free text and may also begin with "solid".
                    if(count>0 && stream.Length==84+50L*count)
                    {
                        OriginalPointCount=checked(count*3);
                        foreach(int i in Samples(count,maximum))
                        {
                            token.ThrowIfCancellationRequested();
                            stream.Position=84+50L*i+12;
                            for(int k=0;k<3;k++)AddPoint(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle(),true);
                        }
                        return;
                    }
                }
                stream.Position=0;
                int total=0;
                using(var text=new StreamReader(stream,Encoding.ASCII,true,65536,true))
                {
                    string line;
                    while((line=text.ReadLine())!=null)
                    {
                        token.ThrowIfCancellationRequested();
                        if(line.Trim().Equals("endfacet",StringComparison.OrdinalIgnoreCase))total++;
                    }
                }
                if(total==0)return;
                OriginalPointCount=checked(total*3);
                stream.Position=0;
                using(var text=new StreamReader(stream,Encoding.ASCII,true,65536,true))
                using(var selected=Samples(total,maximum).GetEnumerator())
                {
                    selected.MoveNext();
                    int face=0,n=0;
                    string line;
                    while((line=text.ReadLine())!=null)
                    {
                        token.ThrowIfCancellationRequested();
                        var parts=Fields(line);
                        if(parts.Length==0)continue;
                        if(parts[0].Equals("vertex",StringComparison.OrdinalIgnoreCase))
                        {
                            if(parts.Length<4 || ++n>3)throw new InvalidDataException("STL 三角面顶点数有误。");
                            if(face==selected.Current)AddPoint(Number(parts[1]),Number(parts[2]),Number(parts[3]),true);
                        }
                        else if(parts[0].Equals("endfacet",StringComparison.OrdinalIgnoreCase))
                        {
                            if(n!=3)throw new InvalidDataException("STL 面缺少顶点。");
                            if(face==selected.Current && !selected.MoveNext())break;
                            face++;n=0;
                        }
                    }
                }
            }
        }

        private void LoadObj(string filePath,int maximum,CancellationToken token)
        {
            var points=new List<Point3D>();
            var indices=new List<int>();
            foreach(string raw in File.ReadLines(filePath))
            {
                token.ThrowIfCancellationRequested();
                int hash=raw.IndexOf('#');
                var words=Fields(hash<0?raw:raw.Substring(0,hash));
                if(words.Length==0)continue;
                if(words[0]=="v")
                {
                    if(words.Length<4)throw new InvalidDataException("OBJ 顶点缺少坐标。");
                    points.Add(new Point3D(Number(words[1]),Number(words[2]),Number(words[3])));
                }
                else if(words[0]=="f")
                {
                    var loop=new List<int>();
                    for(int j=1;j<words.Length;j++)
                    {
                        string index=words[j].Split('/')[0];
                        if(!int.TryParse(index,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)||n==0)
                            throw new InvalidDataException("OBJ 的顶点编号无效。");
                        n=n<0?points.Count+n:n-1;
                        if(n<0||n>=points.Count)throw new InvalidDataException("OBJ 的面引用了不存在的顶点。");
                        if(loop.Count==0||loop[loop.Count-1]!=n)loop.Add(n);
                    }
                    if(loop.Count>1&&loop[0]==loop[loop.Count-1])loop.RemoveAt(loop.Count-1);
                    if(loop.Count<3)throw new InvalidDataException("OBJ 的面缺少顶点。");
                    if(loop.Count==3)indices.AddRange(loop);
                    else foreach(int k in SurfacePolygon.Triangulate(loop.Select(i=>points[i]).ToList()))indices.Add(loop[k]);
                }
            }
            OriginalPointCount=points.Count;
            if(indices.Count==0)
            {
                foreach(int i in Samples(points.Count,maximum))
                {
                    var p=points[i];
                    AddPoint((float)p.X,(float)p.Y,(float)p.Z);
                }
                return;
            }
            var map=new Dictionary<int,int>();
            foreach(int i in Samples(indices.Count/3,maximum))
            {
                token.ThrowIfCancellationRequested();
                for(int k=0;k<3;k++)
                {
                    int source=indices[3*i+k];
                    if(!map.TryGetValue(source,out int dest))
                    {
                        Point3D p=points[source];
                        dest=Vertices.Count/3;
                        map[source]=dest;
                        AddPoint((float)p.X,(float)p.Y,(float)p.Z);
                    }
                    Triangles.Add(dest);
                }
            }
        }
    }
}
