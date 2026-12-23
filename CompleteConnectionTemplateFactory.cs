using System;
using System.Collections.Generic;
using System.Linq;
using EBAPI.Core;
using GuiDB;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    /// <summary>One native construction path for verified preview and final
    /// connection instances. Does not run old heuristic placement routines or
    /// silently substitute the element class's default detail dimensions.</summary>
    public static class CompleteConnectionTemplateFactory
    {
        private static readonly Dictionary<string,string[]> Fields=new Dictionary<string,string[]>{
            {"straight",("LeftW RightW LeftBolt RightBolt PlateHeight PlateThickness BoltDiameter GrooveExtension GrooveDepth GapStart GapEnd CustomZOffsets GrooveAxialOvercutMm").Split(' ')},
            {"corner",("Leg1Length Leg2Length CornerOffset1 CornerOffset2 Gap1Start Gap1End Gap2Start Gap2End PlateHeight PlateThickness BoltDiameter GrooveExtension GrooveDepth GrooveAxialOvercutMm").Split(' ')},
            {"slab",("BaseWidth BaseHeight PlateThickness BoltDiameter EdgeDist CenterGap GrooveExt GrooveDepth BoltNumPerSide").Split(' ')},
            {"vertical_l",("PlateWidth WallLegLength SlabLegLength PlateThickness BoltDiameter EdgeDist GrooveExt GrooveDepth BoltHoleDepth IsFlatPad").Split(' ')},
            {"cover",("PlateWidth LegLength PlateThickness BoltDiameter EdgeDist GrooveExt GrooveDepth BoltHoleDepth CustomZOffsets").Split(' ')}
        };
        private static readonly string[] OptionalStraightFields =
        {
            "CustomRightZOffsets", "SecondGapStart", "SecondGapEnd", "ThroughWallThickness", "IsContinuousWallBackingPlate"
        };
        private static bool Finite(double value){return !double.IsNaN(value)&&!double.IsInfinity(value);}
        public static bool Equivalent(JToken expected,JToken actual)
        {
            if(expected==null||actual==null)return expected==actual;
            bool en=expected.Type==JTokenType.Integer||expected.Type==JTokenType.Float;
            bool an=actual.Type==JTokenType.Integer||actual.Type==JTokenType.Float;
            if(en&&an){double a=(double)expected,b=(double)actual;return Finite(a)&&Finite(b)&&a==b;}
            var eo=expected as JObject;var ao=actual as JObject;
            if(eo!=null&&ao!=null)
            {
                var names=eo.Properties().Select(p=>p.Name).ToArray();
                return new HashSet<string>(names).SetEquals(ao.Properties().Select(p=>p.Name))&&names.All(n=>Equivalent(eo[n],ao[n]));
            }
            var ea=expected as JArray;var aa=actual as JArray;
            if(ea!=null&&aa!=null)return ea.Count==aa.Count&&ea.Select((v,i)=>Equivalent(v,aa[i])).All(v=>v);
            return JToken.DeepEquals(expected,actual);
        }
        private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        private static string Kind(DbElement element)
        {
            if(element is EbStraightPlate)return "straight";
            if(element is EbLShapedPlate)return "corner";
            if(element is EbSlabPlate)return "slab";
            if(element is EbVerticalLPlate)return "vertical_l";
            if(element is EbCoverPlate)return "cover";
            throw new InvalidOperationException("不支持的原生连接模板。");
        }
        public static JObject GeometryProperties(DbElement element)
        {
            Require(element!=null,"缺少原生连接图元。");
            string kind=Kind(element);var properties=new JObject();
            foreach(var name in Fields[kind])
            {
                object value=element.GetType().GetProperty(name).GetValue(element,null);
                properties[name]=value==null?JValue.CreateNull():JToken.FromObject(value);
            }
            if (element is EbStraightPlate straight && straight.ThroughWallThickness > 0)
            {
                foreach (string name in OptionalStraightFields)
                {
                    object value = element.GetType().GetProperty(name).GetValue(element, null);
                    properties[name] = value == null ? JValue.CreateNull() : JToken.FromObject(value);
                }
            }
            return properties;
        }
        public static JObject Describe(DbElement element,string source,string viewId,IEnumerable<string> ownerIds)
        {
            Require(element!=null&&!string.IsNullOrWhiteSpace(source)&&!string.IsNullOrWhiteSpace(viewId),"连接模板及来源、楼层身份必须完整。");
            string kind=Kind(element);var properties=GeometryProperties(element);
            var owners=ownerIds?.Distinct().OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            Require(owners!=null&&owners.Length>0&&owners.All(x=>!string.IsNullOrWhiteSpace(x)),"连接缺少实际构件归属。");
            return new JObject{["schema"]="easybim-complete-connection-template-v1",["id"]=element.UniqueId,
                ["kind"]=kind,["template_source"]=source,["view_id"]=viewId,["owner_panel_ids"]=new JArray(owners),
                ["points_xyz_mm"]=new JArray(element.ConPts.Select(p=>new JArray(p.X,p.Y,p.Z))),
                ["properties"]=properties,
                ["assembly_id"]=Convert.ToString(element.GetType().GetProperty("LayoutAssemblyId")?.GetValue(element,null))};
        }
        public static DbElement CreateDetached(JObject specification)
        {
            Require((string)specification?["schema"]=="easybim-complete-connection-template-v1","原生连接模板协议不匹配。");
            string kind=(string)specification["kind"];
            Require(kind!=null&&Fields.ContainsKey(kind),"不支持的原生连接模板。");
            Require(!string.IsNullOrWhiteSpace((string)specification["template_source"])
                &&!string.IsNullOrWhiteSpace((string)specification["id"])
                &&!string.IsNullOrWhiteSpace((string)specification["view_id"]),"连接模板身份和来源不完整。");
            var owners=specification["owner_panel_ids"] as JArray;
            Require(owners!=null&&owners.Count>0&&owners.All(x=>!string.IsNullOrWhiteSpace((string)x)),"连接缺少实际构件归属。");
            var points=specification["points_xyz_mm"] as JArray;
            int count=kind=="corner"?5:kind=="vertical_l"?4:3;
            Require(points!=null&&points.Count==count,"连接模板控制点数量错误。");
            var actual=points.Select(row=>{
                var coordinates=row as JArray;Require(coordinates!=null&&coordinates.Count==3,"连接控制点必须是XYZ三维坐标。");
                var p=coordinates.Select(v=>(double)v).ToArray();Require(p.All(Finite),"连接控制点必须有限。");
                return new DbPt(p[0],p[1],p[2]);}).ToArray();
            Require(actual.Skip(1).All(p=>Math.Pow(p.X-actual[0].X,2)+Math.Pow(p.Y-actual[0].Y,2)+Math.Pow(p.Z-actual[0].Z,2)>1e-12),"连接模板方向控制点退化。");
            DbElement element;
            if(kind=="straight")element=new EbStraightPlate(actual[0],actual[1],actual[2],true);
            else if(kind=="corner")element=new EbLShapedPlate(actual[0],actual[1],actual[2],actual[3],actual[4],true);
            else if(kind=="slab")element=new EbSlabPlate(actual[0],actual[1],actual[2],true);
            else if(kind=="vertical_l")element=new EbVerticalLPlate(actual[0],actual[1],actual[2],actual[3],true);
            else element=new EbCoverPlate(actual[0],actual[1],actual[2],true);
            element.UniqueId=(string)specification["id"];
            var initializing=element.GetType().GetProperty("IsInitializing");initializing.SetValue(element,true,null);
            var values=specification["properties"] as JObject;
            var required = new HashSet<string>(Fields[kind]);
            var supplied = new HashSet<string>(values?.Properties().Select(p => p.Name) ?? Enumerable.Empty<string>());
            Require(supplied.SetEquals(required) || (kind == "straight" && supplied.SetEquals(required.Concat(OptionalStraightFields))),
                "连接模板必须提供全部构造尺寸，不允许使用默认值或额外属性。");
            foreach(string name in supplied)
            {
                var property=element.GetType().GetProperty(name);var token=values[name];
                object value=token.Type==JTokenType.Null?null:token.ToObject(property.PropertyType);
                if(value is double)Require(Finite((double)value),"连接构造尺寸必须有限。");
                if(value is List<double>)Require(((List<double>)value).All(Finite),"螺栓局部位置必须有限。");
                property.SetValue(element,value,null);
            }
            var assembly=element.GetType().GetProperty("LayoutAssemblyId");
            if(assembly!=null)assembly.SetValue(element,(string)specification["assembly_id"]??"",null);
            initializing.SetValue(element,false,null);
            // Detached only: no Activate/CalSolid/AddElement/Document mutation.
            return element;
        }
    }
}
