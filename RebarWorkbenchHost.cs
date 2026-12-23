using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using Newtonsoft.Json;

namespace Axisnetextr
{
    [CommandType("Complex", "配筋与生产深化")]
    public sealed class Cmd_RebarWorkbench : IExternalCommand
    {
        public Result Execute(ExternalCommandData data)
        { RebarWorkbenchHost.Open(data,1); return Result.Succeeded; }
    }
    [CommandType("Complex", "结构出图")]
    public sealed class Cmd_StructuralDrawings : IExternalCommand
    {
        public Result Execute(ExternalCommandData data)
        { RebarWorkbenchHost.Open(data,3); return Result.Succeeded; }
    }
    public static class RebarWorkbenchHost
    {
        private sealed class State
        {
            public State() { }
            public RebarProject Project;
            public RebarWorkbenchWindow Window;
            public string FilePath;
        }
        private static readonly ConditionalWeakTable<Document, State> States = new ConditionalWeakTable<Document, State>();
        public static void Open(ExternalCommandData data) => Open(data,1);
        internal static void Open(ExternalCommandData data,int tab)
        {
            data.UI.RunInMainThread(() =>
            {
                try
                {
                    var state = States.GetOrCreateValue(data.Document);
                    if (state.Window != null) { state.Window.Activate(); state.Window.OpenPage(tab); return; }
                    var snapshot = Capture(data.Document);
                    if (state.Project == null) state.Project = new RebarProject { Model = snapshot };
                    else RebarWorkflow.Refresh(state.Project, snapshot);
                    var window = new RebarWorkbenchWindow(state.Project, () => Capture(data.Document),
                        () => ConnectionLayoutWindow.Open(data, 0), state.FilePath,
                        (project,floor)=>RebarNativeDrawings.Generate(data,project,floor),
                        (project,floor,progress)=>RebarNativeDrawings.GenerateAsync(data,project,floor,progress));
                    state.Window = window;
                    window.WritePreview = (prepared, progress) =>
                        RebarNativeDrawings.WriteCheckedAsync(data, window.Project, prepared.Project, prepared.Sheets, prepared.Scales, progress);
                    window.PreviewScales=()=>window.Project.Model.Members.Select(m=>m.FloorId).Distinct()
                        .ToDictionary(id=>id,id=>data.Document.GetViewByUniqueId(id)?.ViewScale??100);
                    window.OpenPage(tab);
                    window.Closed += (s, e) => { state.Project = window.Project; state.FilePath = window.ProjectPath; state.Window = null; };
                    if (System.Windows.Application.Current != null) window.Owner = System.Windows.Application.Current.MainWindow;
                    window.Show();
                }
                catch (Exception ex) { System.Windows.MessageBox.Show(ex.Message, "配筋与生产深化"); }
            });
        }
        private static bool IsConnection(DbElement e)
        { return e is EbVerticalLPlate || e is EbLShapedPlate || e is EbStraightPlate || e is EbSlabPlate || e is EbCoverPlate; }
        private static string ScalarContent(DbElement e)
        {
            var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (var prop in e.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (!prop.CanRead || prop.GetIndexParameters().Length != 0) continue;
                var t = prop.PropertyType;
                if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || prop.Name=="CustomZOffsets" || prop.Name=="CustomRightZOffsets")
                {
                    var value = prop.GetValue(e, null);
                    if (value is double && !RebarWorkflow.Finite((double)value)) throw new InvalidOperationException("模型参数无效：" + e.UniqueId + " / " + prop.Name);
                    fields[prop.Name] = value;
                }
            }
            return JsonConvert.SerializeObject(fields);
        }
        private static RebarGroup Group(string face, string direction, double dia, double spacing)
        { return new RebarGroup { Face = face, Direction = direction, Diameter = dia, Spacing = spacing }; }
        public static RebarModelSnapshot Capture(Document doc)
        {
            var snapshot = new RebarModelSnapshot();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stamps = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var modelHoles=new Dictionary<string,List<EbWallHole>>();
            var floors = doc.GetViews(ViewFilter.FloorView);
            var views = floors == null ? new List<View>() : floors.Select(v => doc.GetViewByUniqueId(v.UniqueId)).Where(v => v != null).ToList();
            if (views.Count == 0 && doc.ActiveView2D != null) views.Add(doc.ActiveView2D);
            foreach (var view in views)
            {
                foreach (var element in doc.GetElements(view))
                {
                    var wall = element as EbWallPanel; var slab = element as EbSlab;
                    bool connection = IsConnection(element);
                    if (wall == null && slab == null && !(element is EbWallHole) && !connection) continue;
                    if (!seen.Add(element.UniqueId)) continue;
                    var pts = element.ConPts == null ? new double[0] : element.ConPts.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray();
                    if (pts.Any(n => !RebarWorkflow.Finite(n))) throw new InvalidOperationException("模型坐标无效：" + element.UniqueId);
                    string scalars = ScalarContent(element);
                    if(element is EbWallHole opening)
                    {
                        if(!modelHoles.TryGetValue(view.UniqueId,out var byFloor))
                            modelHoles[view.UniqueId]=byFloor=new List<EbWallHole>();
                        byFloor.Add(opening);
                    }
                    stamps[element.UniqueId] = JsonConvert.SerializeObject(new { type = element.GetType().Name, points = pts, scalar = scalars, floor = view.UniqueId, bottom = view.BotLevel, top = view.TopLevel });
                    if (connection)
                    {
                        snapshot.Connections.Add(new RebarConnection { Uid = element.UniqueId, Floor = view.ViewName, FloorId=view.UniqueId, Geometry=pts, Type = ConnectionName(element), Parameters = scalars, GrooveTriangles=RebarNativeDrawings.CaptureGrooveTriangles(element),SurfaceTriangles=RebarNativeDrawings.ReadSurfaceTriangles(element.GetSoftSolid()) });
                        continue;
                    }
                    if (wall == null && slab == null) continue;
                    if (pts.Length < (wall != null ? 6 : 12)) throw new InvalidOperationException("构件控制点不足：" + element.UniqueId);
                    string code = element.UniqueId.Length > 8 ? element.UniqueId.Substring(0, 8) : element.UniqueId;
                    var member = new RebarMember { Uid = element.UniqueId, Name = (wall != null ? "墙板 " : "楼板 ") + code,
                        Floor = view.ViewName, FloorId = view.UniqueId, Kind = wall != null ? "wall" : "slab", Geometry = pts, DetailParameters=scalars,SurfaceTriangles=RebarNativeDrawings.ReadSurfaceTriangles(element.GetSoftSolid()) };
                    if (wall != null)
                    {
                        member.Width = wall.WallLength; member.Height = wall.TopBaseElev - wall.BotBaseElev; member.Thickness = wall.Thickness; member.Material = wall.MaterialStrength.ToString();
                        foreach (string face in new[] { "面 A", "面 B" })
                        {
                            member.ExistingGroups.Add(Group(face, "竖向", wall.VerticalRebarDia, wall.VerticalRebarSpacing));
                            member.ExistingGroups.Add(Group(face, "水平", wall.HorizontalRebarDia, wall.HorizontalRebarSpacing));
                        }
                    }
                    else
                    {
                        member.Width = Distance(pts, 0, 3); member.Height = Distance(pts, 3, 6); member.Thickness = slab.Thickness; member.Material = slab.MaterialStrength.ToString();
                        member.ExistingGroups.Add(Group("顶面", "X", slab.TopRebarDiaX, slab.TopRebarSpacingX));
                        member.ExistingGroups.Add(Group("顶面", "Y", slab.TopRebarDiaY, slab.TopRebarSpacingY));
                        member.ExistingGroups.Add(Group("底面", "X", slab.BotRebarDiaX, slab.BotRebarSpacingX));
                        member.ExistingGroups.Add(Group("底面", "Y", slab.BotRebarDiaY, slab.BotRebarSpacingY));
                    }
                    if (!RebarWorkflow.Positive(member.Width) || !RebarWorkflow.Positive(member.Height) || !RebarWorkflow.Positive(member.Thickness)) throw new InvalidOperationException("构件尺寸无效：" + member.Name);
                    snapshot.Members.Add(member);
                }
            }
            foreach(var m in snapshot.Members.Where(m=>m.Kind=="wall"))
            {
                var g=m.Geometry;double dx=g[3]-g[0],dy=g[4]-g[1],len=Math.Sqrt(dx*dx+dy*dy);if(len<0.001)continue;
                dx/=len;dy/=len;
                if(!modelHoles.TryGetValue(m.FloorId,out var floorOpenings))continue;
                foreach(var hole in floorOpenings.Where(h=>h.ConPts!=null&&h.ConPts.Count>=2))
                {
                    var a=hole.ConPts[0];var b=hole.ConPts[1];
                    if(Math.Abs(a.Z-g[2])>1||Math.Abs((a.X-g[0])*dy-(a.Y-g[1])*dx)>m.Thickness/2+1||Math.Abs((b.X-g[0])*dy-(b.Y-g[1])*dx)>m.Thickness/2+1)continue;
                    double center=((a.X+b.X)/2-g[0])*dx+((a.Y+b.Y)/2-g[1])*dy;
                    double left=Math.Max(0,center-hole.OpeningWidth/2),right=Math.Min(m.Width,center+hole.OpeningWidth/2);
                    double sill=hole.IsDoor?0:hole.SillHeight;
                    double bottom=Math.Max(0,sill),top=Math.Min(m.Height,sill+hole.OpeningHeight);
                    if(right>left&&top>bottom)m.Openings.Add(new[]{left,bottom,right,top});
                }
            }
            RebarWorkflow.ClassifyMemberSides(snapshot);
            snapshot.Members = snapshot.Members.OrderBy(m => m.Floor, StringComparer.Ordinal).ThenBy(m => m.Uid, StringComparer.Ordinal).ToList();
            snapshot.Connections = snapshot.Connections.OrderBy(c => c.Uid, StringComparer.Ordinal).ToList();
            snapshot.Fingerprint = RebarWorkflow.Hash(JsonConvert.SerializeObject(stamps));
            return snapshot;
        }
        private static double Distance(double[] p, int a, int b)
        { return Math.Sqrt(Math.Pow(p[a] - p[b], 2) + Math.Pow(p[a + 1] - p[b + 1], 2) + Math.Pow(p[a + 2] - p[b + 2], 2)); }
        private static string ConnectionName(DbElement e)
        { return e is EbVerticalLPlate ? "墙—板 L 形钢板" : e is EbLShapedPlate ? "转角 L 形钢板" : e is EbStraightPlate ? "直钢板" : e is EbSlabPlate ? "楼板拼缝钢板" : "盖板"; }
    }
}
