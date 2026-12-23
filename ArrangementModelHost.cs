using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EBAPI.Core;
using EBAPI.Enums;
using EBCore;
using GuiDB;

namespace Axisnetextr
{
    public static class ArrangementModelHost
    {
        public static List<View> Floors(Document doc)
        {
            var result=new List<View>();var list=doc.GetViews(ViewFilter.FloorView);
            if(list!=null)foreach(var v in list){var f=doc.GetViewByUniqueId(v.UniqueId);if(f!=null)result.Add(f);}return result;
        }
        public static void VerifyFiles(ArchitecturalProject p)
        {
            foreach(var f in p.Sources)if(!File.Exists(f.Path)||DrawingSession.Hash(f.Path)!=f.FileHash)throw new InvalidOperationException("建筑图纸缺失或已变化："+f.FloorName);
        }
        public static bool HasTrackedElements(Document doc)
        {return Floors(doc).Any(v=>doc.GetElements(v).Any(e=>!string.IsNullOrEmpty((e as EbWallPanel)?.ArrangementSchemeId)||!string.IsNullOrEmpty((e as EbSlab)?.ArrangementSchemeId)));}
        public static int SynchronizeFloors(Document doc,ArrangementScheme scheme)
        {
            var plan=ArrangementEngine.PlanFloorSync(scheme,Floors(doc).Select(v=>new ArrangementHostFloor{Id=v.UniqueId,Name=v.ViewName,Bottom=v.BotLevel,Top=v.TopLevel}));
            var created=new Dictionary<string,View>();
            using(new Transaction("同步结构方案建模楼层"))return ArrangementEngine.ApplyFloorSync(scheme,plan,row=>
            {
                var view=doc.CreateFloorView(row.Top,row.Bottom,row.Name,"Floor");if(view==null)throw new InvalidOperationException(row.Name+"：创建宿主楼层失败。");
                created.Add(view.UniqueId,view);return new ArrangementHostFloor{Id=view.UniqueId,Name=view.ViewName,Bottom=view.BotLevel,Top=view.TopLevel};
            },host=>doc.DeleteView(created[host.Id]));
        }
        public static void CreateMissingFloors(Document doc,ArrangementScheme s)
        {
            var existing=Floors(doc);var missing=s.Floors.Where(f=>string.IsNullOrWhiteSpace(f.ViewId)).ToList();
            if(missing.Select(f=>f.Name).Distinct().Count()!=missing.Count||missing.Any(f=>string.IsNullOrWhiteSpace(f.Name)||existing.Any(v=>v.ViewName==f.Name)))throw new InvalidOperationException("待建楼层名称重复或已存在；请先映射现有楼层。");
            if(missing.Any(f=>!f.Top.HasValue||!f.Bottom.HasValue||!StructuralLayoutWorkflow.Finite(f.Top.Value)||!StructuralLayoutWorkflow.Finite(f.Bottom.Value)||f.Top<=f.Bottom||f.Top.Value!=Math.Truncate(f.Top.Value)||f.Bottom.Value!=Math.Truncate(f.Bottom.Value)||f.Top>int.MaxValue||f.Bottom<int.MinValue))throw new InvalidOperationException("宿主楼层创建需要有效的整数毫米标高。");
            var created=new List<Tuple<ArrangementFloor,View>>();
            using(new Transaction("创建结构方案楼层"))
            {
                try{foreach(var f in missing){var v=doc.CreateFloorView((int)f.Top.Value,(int)f.Bottom.Value,f.Name,"Floor");created.Add(Tuple.Create(f,v));}foreach(var row in created)row.Item1.ViewId=row.Item2.UniqueId;}
                catch{foreach(var row in created){doc.DeleteView(row.Item2);row.Item1.ViewId=null;}throw;}
            }
            s.ConfirmedStamp=null;
        }
        public static bool TrySelection(Document doc,ArchitecturalProject p,out HashSet<string> ids,out string reason)
        {
            ids=null;reason=null;var ws=p.Structure;
            if(ws==null||ws.Bindings==null||ws.Bindings.Count==0){reason="请在结构布置中确认方案并生成结构模型。";return false;}
            var s=ws.Schemes.FirstOrDefault(x=>x.Id==ws.BuiltSchemeId);
            if(s==null||ws.SelectedId!=s.Id||s.ConfirmedStamp!=ws.BuiltStamp||s.ConfirmedStamp!=ArrangementEngine.Stamp(s)) {reason="结构方案已改变或切换，请重新确认并生成模型。";return false;}
            var errors=ArrangementEngine.Check(p,s,true);if(errors.Any(x=>x.Blocking)){reason=string.Join("\n",errors);return false;}
            try
            {
                VerifyFiles(p);
                ids=new HashSet<string>(ws.Bindings.Select(x=>x.NativeId));
                var selectedIds=ids;var current=StructuralLayoutHost.Capture(doc).Where(x=>selectedIds.Contains(x.Id)).ToList();
                if(current.Count!=ids.Count||StructuralLayoutWorkflow.InputFingerprint(current)!=ws.ModelStamp){ids=null;reason="已生成模型发生修改、划分或删除，请核对模型与方案关系。";return false;}
                return true;
            }
            catch(Exception ex){ids=null;reason=ex.Message;return false;}
        }
        private static ArrangementGrid.Change GridChanges(Document doc, ArchitecturalProject p,
            ArrangementScheme scheme, ArrangementFloor floor, View view)
        {
            var plan=ArrangementGrid.Draft(p,scheme,floor);
            return ArrangementGrid.Reconcile(plan,doc.GetElements(view).OfType<MyDemoAxis>());
        }

        private static string ApplyGrid(ExternalCommandData data,
            List<Tuple<DbElement,View,ArrangementBinding>> additions, List<Tuple<DbElement,View>> retire,
            int total, int preserved)
        {
            if (total==0) return "本层没有可整理的建筑轴线。";
            string kept=preserved>0 ? " 保留 "+preserved+" 条手工轴线。" : "";
            if (additions.Count==0 && retire.Count==0) return "轴网已是当前布置，共 "+total+" 条。"+kept;
            var added=new List<DbElement>();
            var removed=new List<Tuple<DbElement,View>>();
            var doc=data.Document;
            using(new Transaction("整理平面轴网"))
            {
                bool previous=TransManager.TransClose;
                TransManager.TransClose=true;
                try
                {
                    foreach(var row in additions)
                    {
                        doc.AddElement(row.Item1,row.Item2);
                        added.Add(row.Item1);
                        ((MyDemoAxis)row.Item1).Activate();
                    }
                    foreach(var row in retire)
                    {
                        doc.RemoveElement(row.Item1);
                        removed.Add(row);
                    }
                }
                catch
                {
                    foreach(var row in removed)doc.AddElement(row.Item1,row.Item2);
                    foreach(var item in added)doc.RemoveElement(item);
                    throw;
                }
                finally { TransManager.TransClose=previous; }
            }
            data.UI.RedrawAllViews();
            return "轴网已整理，共 "+total+" 条。"+kept;
        }

        public static string RefreshGrid(ExternalCommandData data, ArchitecturalProject p, ArrangementScheme scheme,
            ArrangementFloor floor)
        {
            if (data==null || floor==null) return "请先选择模型楼层。";
            var view=Floors(data.Document).SingleOrDefault(v=>v.UniqueId==floor.ViewId);
            if(view==null || !floor.Bottom.HasValue) return "请先在楼层与参数中关联建模楼层。";
            var change=GridChanges(data.Document,p,scheme,floor,view);
            return ApplyGrid(data,change.Add.Select(a=>Tuple.Create((DbElement)a,view,(ArrangementBinding)null)).ToList(),
                change.Remove.Select(a=>Tuple.Create((DbElement)a,view)).ToList(),change.Count,change.Retained);
        }

        public static string Build(ExternalCommandData data,ArchitecturalProject p,ArrangementScheme s)
        {
            VerifyFiles(p);var errors=ArrangementEngine.Check(p,s,true);
            if(errors.Any(x=>x.Blocking)||s.ConfirmedStamp!=ArrangementEngine.Stamp(s))throw new InvalidOperationException("请先检查并确认当前方案。\n"+string.Join("\n",errors));
            var doc=data.Document;var ws=p.Structure;var views=Floors(doc);var targets=new Dictionary<string,View>();
            foreach(var f in s.Floors)
            {
                var v=views.SingleOrDefault(x=>x.UniqueId==f.ViewId);
                if(v==null)throw new InvalidOperationException(f.Name+"：请先在楼层设置中映射宿主楼层，或使用“创建缺失楼层”。");
                if(Math.Abs(v.BotLevel-f.Bottom.Value)>1||Math.Abs(v.TopLevel-f.Top.Value)>1)throw new InvalidOperationException(f.Name+"：方案 "+f.Bottom+"～"+f.Top+" mm，宿主 "+v.BotLevel+"～"+v.TopLevel+" mm。请在“统一设计条件”点击“保存并同步建模楼层”，或“采用所选楼层标高”。");
                targets.Add(f.SourceId,v);
            }
            if(targets.Values.Select(v=>v.UniqueId).Distinct().Count()!=targets.Count)throw new InvalidOperationException("不同建筑楼层不能映射到同一个宿主楼层。");
            HashSet<string> same;string reason;
            bool unchangedModel=ws.BuiltSchemeId==s.Id&&ws.BuiltStamp==s.ConfirmedStamp&&TrySelection(doc,p,out same,out reason);
            var all=views.SelectMany(v=>doc.GetElements(v).Select(e=>Tuple.Create(e,v))).GroupBy(x=>x.Item1.UniqueId).Select(g=>g.First()).ToList();
            var oldIds=new HashSet<string>(ws.Bindings.Select(b=>b.NativeId));
            var targetIds=new HashSet<string>(targets.Values.Select(v=>v.UniqueId));
            var old=all.Where(x=>oldIds.Contains(x.Item1.UniqueId)).ToList();
            if(oldIds.Count>0)
            {
                var captured=StructuralLayoutHost.Capture(doc).Where(x=>oldIds.Contains(x.Id)).ToList();
                if(captured.Count!=oldIds.Count||StructuralLayoutWorkflow.InputFingerprint(captured)!=ws.ModelStamp)throw new InvalidOperationException("上一版模型已被修改或划分，不能覆盖。请保留现有成果，在独立工程中生成新方案。");
            }
            // Preflight all native elements and enums before changing the document.
            var pending=new List<Tuple<DbElement,View,ArrangementBinding>>();
            var retire=new List<Tuple<DbElement,View>>();
            int gridCount=0,kept=0;
            foreach(var f in s.Floors)
            {
                var target=targets[f.SourceId];
                var change=GridChanges(doc,p,s,f,target);
                gridCount+=change.Count;
                kept+=change.Retained;
                pending.AddRange(change.Add.Select(a=>Tuple.Create((DbElement)a,target,(ArrangementBinding)null)));
                retire.AddRange(change.Remove.Select(a=>Tuple.Create((DbElement)a,target)));
            }
            if(unchangedModel)
            {
                if(pending.Count==0 && retire.Count==0)return "当前方案与原生模型一致，无需重复生成。";
                return ApplyGrid(data,pending,retire,gridCount,kept);
            }
            old.AddRange(retire);
            foreach(var m in ArrangementEngine.LayoutMembers(p,s).Where(m=>m.Included))
            {
                ConcreteStrength material;if(!Enum.TryParse(m.Material,out material)||!Enum.IsDefined(typeof(ConcreteStrength),material))throw new InvalidOperationException(m.Name+"：材料等级无效。");
                var f=s.Floors.Single(x=>x.SourceId==m.FloorId);var g=ArrangementEngine.PanelGeometry(s,m);DbElement element;
                if(m.Kind=="wall")
                {
                    var w=new EbWallPanel(new DbPt(g[0],g[1],f.Bottom.Value),new DbPt(g[2],g[3],f.Bottom.Value),f.Bottom.Value,f.Top.Value,false);
                    w.Thickness=m.Thickness.Value;w.MaterialStrength=material;w.SeismicGrade=m.SeismicGrade.Value;w.IsPrefab=true;
                    w.HasNotch=false;w.LapWidth=m.LapWidth;w.LapDepth=m.LapDepth;w.HasParapetWall=false;w.ParapetWallHeight=m.ParapetWallHeight;w.HasRabbet=false;w.RabbetTopWidth=m.RabbetTopWidth;w.RabbetBottomWidth=m.RabbetBottomWidth;w.RabbetDepth=m.RabbetDepth;w.HasBottomRabbet=false;w.ArrangementSchemeId=s.Id;w.ArrangementMemberId=m.Id;w.ArchitecturalSourceIds=string.Join(";",m.SourceIds);element=w;
                    foreach(var o in ArrangementEngine.Openings(p,m))
                    {
                        var z=ArchitecturalWorkflow.Points(o.Coordinates);
                        var hole=new EbWallHole(new DbPt(z[0]+f.OffsetX,z[1]+f.OffsetY),new DbPt(z[2]+f.OffsetX,z[3]+f.OffsetY),f.Bottom.Value);
                        hole.OpeningWidth=Math.Sqrt(Math.Pow(z[2]-z[0],2)+Math.Pow(z[3]-z[1],2));hole.OpeningHeight=o.Height.Value;hole.SillHeight=ArchitecturalTopology.OpeningSill(o).Value;hole.WallThickness=m.Thickness.Value;hole.IsDoor=ArchitecturalTopology.IsDoor(o);
                        pending.Add(Tuple.Create((DbElement)hole,targets[f.SourceId],new ArrangementBinding{NativeId=hole.UniqueId,MemberId=m.Id,SourceId=o.Id}));
                    }
                }
                else
                {
                    double slabTop=ArrangementEngine.SlabTop(s,m);var pts=Enumerable.Range(0,4).Select(i=>new DbPt(g[2*i],g[2*i+1],slabTop)).ToList();
                    var slab=new EbSlab(pts,slabTop,m.Thickness.Value){MaterialStrength=material,IsPrefab=true,LayoutSpanDirection=m.Direction,CantileverRootEdge=m.CantileverRootEdge,ArrangementSchemeId=s.Id,ArrangementMemberId=m.Id,ArchitecturalSourceIds=string.Join(";",m.SourceIds)};element=slab;
                }
                pending.Add(Tuple.Create(element,targets[f.SourceId],new ArrangementBinding{NativeId=element.UniqueId,MemberId=m.Id,SourceId=string.Join(";",m.SourceIds)}));
            }
            var added=new List<DbElement>();var removed=new List<Tuple<DbElement,View>>();string modelStamp;
            using(new Transaction("确认结构布置并生成墙板模型"))
            {
                bool previous=TransManager.TransClose;TransManager.TransClose=true;
                try
                {

                    foreach(var row in pending){doc.AddElement(row.Item1,row.Item2);added.Add(row.Item1);}
                    foreach(var row in old){doc.RemoveElement(row.Item1);removed.Add(row);}
                    foreach(var row in pending){var w=row.Item1 as EbWallPanel;var h=row.Item1 as EbWallHole;var slab=row.Item1 as EbSlab;if(h!=null){h.Activate();h.CalSolid();}if(slab!=null){slab.Activate();slab.CalSolid();}if(w!=null){w.Activate();w.ElePreCut();w.EleCut();w.CalSolid();}}
                    foreach(var axis in added.OfType<MyDemoAxis>())axis.Activate();
                    var ids=new HashSet<string>(pending.Where(row=>row.Item3!=null).Select(row=>row.Item1.UniqueId));var captured=StructuralLayoutHost.Capture(doc).Where(x=>ids.Contains(x.Id)).ToList();
                    if(captured.Count!=ids.Count)throw new InvalidOperationException("原生模型回读数量不一致。");
                    modelStamp=StructuralLayoutWorkflow.InputFingerprint(captured);
                }
                catch
                {

                    foreach(var e in added)doc.RemoveElement(e);
                    foreach(var e in removed)doc.AddElement(e.Item1,e.Item2);
                    throw;
                }
                finally{TransManager.TransClose=previous;}
            }
            ws.Bindings=pending.Where(x=>x.Item3!=null).Select(x=>x.Item3).ToList();ws.BuiltSchemeId=s.Id;ws.BuiltStamp=s.ConfirmedStamp;ws.ModelStamp=modelStamp;
            StructuralLayoutHost.Invalidate(doc);data.UI.RedrawAllViews();return "已生成 "+pending.Count+" 个墙板、楼板、洞口及轴网对象，可进入构件划分。请保存项目记录；方案确认不代表结构验算通过。";
        }
    }
}
