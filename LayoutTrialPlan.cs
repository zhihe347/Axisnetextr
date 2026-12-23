using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    // first_partition seams are in model coordinates. For a vertical wall
    // seam, its XY projection is a point. Keep it distinct from a slab seam.
    internal sealed class LayoutTrialPlan
    {
        internal sealed class Group
        {
            internal string[] Sources;
            internal List<double[]> Lines=new List<double[]>();
            internal List<double> Widths=new List<double>();
            internal bool Wall;
        }
        private readonly List<Group> groups=new List<Group>();
        internal bool Available;
        internal bool HasSeams=>groups.Any(g=>g.Lines.Count>0);

        internal static LayoutTrialPlan Read(JObject preview)
        {
            var plan=new LayoutTrialPlan();
            if((string)preview?["status"]!="preview_available")return plan;
            return ReadGeometry(preview["geometry_result"] as JObject);
        }
        internal static LayoutTrialPlan ReadGeometry(JObject geometry)
        {
            var plan=new LayoutTrialPlan();
            var rows=geometry?["groups"] as JArray;
            if(rows==null)return plan;
            foreach(var row in rows.OfType<JObject>())
            {
                var selected=(row["candidates"] as JArray)?.First as JObject;
                if(selected==null)continue;
                var group=new Group {
                    Sources=(selected["source_ids"] as JArray)?.Values<string>().ToArray()??new string[0],
                    Wall=(string)selected["element_category"]=="wall"
                };
                foreach(var segment in (selected["seam_segments"] as JArray??new JArray()).OfType<JObject>())
                {
                    var a=segment["start_mm"] as JArray;
                    var b=segment["end_mm"] as JArray;
                    if(a==null||b==null||a.Count<2||b.Count<2)continue;
                    if(group.Wall&&(string)segment["kind"]!="wall_vertical")continue;
                    group.Lines.Add(new[]{(double)a[0],(double)a[1],(double)b[0],(double)b[1]});
                }
                foreach(var dimension in (selected["panel_dimensions"] as JArray??new JArray()).OfType<JObject>())
                    if((double?)dimension["actual_width_mm"] is double value)group.Widths.Add(value);
                plan.groups.Add(group);
            }
            plan.Available=plan.groups.Count>0;
            return plan;
        }
        internal List<Group> ForMember(LayoutAssessment state,string id)
        {
            return groups.Where(g=>g.Sources.Any(key=>state.NativeToMember.TryGetValue(key,out var mapped)
                ? mapped==id : key==id)).ToList();
        }
        internal string Dimensions(LayoutAssessment state,string id)
        {
            if(!Available)return "";
            var widths=ForMember(state,id).SelectMany(g=>g.Widths).ToList();
            if(widths.Count==0)return "";
            string text=string.Join("、",widths.Take(6).Select(v=>v.ToString("0.##")));
            return "试排 "+widths.Count+" 块，实宽 "+text+(widths.Count>6?" 等":"")+" mm";
        }
    }
}
