using System;
using System.Collections.Generic;
using System.Linq;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;

namespace Axisnetextr
{
    // Both actual placement and economic preview execute the same node rules.
    // Preview owns detached copies and never forwards a mutation to Document.
    public sealed partial class ConnectionModelAccess
    {
        private readonly Document document;
        private readonly Dictionary<string, List<DbElement>> preview;
        private readonly Dictionary<string, View> views;
        private readonly Dictionary<string, HashSet<string>> nodeOwners = new Dictionary<string, HashSet<string>>();
        public void RecordNodeOwners(DbElement node, params string[] ids)
        {
            if (!nodeOwners.TryGetValue(node.UniqueId, out var owners))
                nodeOwners[node.UniqueId] = owners = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in ids.Where(id => !string.IsNullOrWhiteSpace(id))) owners.Add(id);
        }
        public bool NodeBelongsTo(DbElement node, string id)
        { return nodeOwners.TryGetValue(node.UniqueId, out var owners) && owners.Contains(id); }
        public IEnumerable<string> NodeOwnerIds(DbElement node)
        { return nodeOwners.TryGetValue(node.UniqueId,out var owners)?owners.ToArray():new string[0]; }
        public void RequireNodeOwners(IEnumerable<DbElement> nodes)
        {
            if (nodes.Any(n => !nodeOwners.TryGetValue(n.UniqueId, out var owners) || owners.Count == 0))
                throw new InvalidOperationException("连接缺少构件归属，不能可靠统计模具类型。请重新生成候选。");
        }
        public bool IsPreview { get { return preview != null; } }
        public void RequireNodeParameters(string step, params double[] values)
        { if(!IsPreview)SlicingEconomicApplication.RequireMatching(SlicingEconomicApplication.NodesFor(document),step,values); }
        public ConnectionModelAccess(Document document) { this.document = document; }
        public ConnectionModelAccess(View view, IEnumerable<DbElement> elements)
        {
            if(view==null)throw new ArgumentNullException(nameof(view));
            preview=new Dictionary<string,List<DbElement>>{{view.UniqueId,elements.Select(e=>e.EleCopy(false)).ToList()}};
            views=new Dictionary<string,View>{{view.UniqueId,view}};
        }
        public ConnectionModelAccess(Document document, IEnumerable<Tuple<DbElement, string>> elements)
        {
            this.document = document;
            preview = new Dictionary<string, List<DbElement>>();
            views = new Dictionary<string, View>();
            foreach (var row in elements)
            {
                if (!(row.Item1 is EbWallPanel) && !(row.Item1 is EbSlab) && !(row.Item1 is EbWallHole)) continue;
                View view;
                if(!views.TryGetValue(row.Item2,out view))view=document.GetViewByUniqueId(row.Item2);
                if (view == null) throw new InvalidOperationException("节点预计算无法解析构件所属视图。");
                if (!preview.ContainsKey(row.Item2)) { preview[row.Item2] = new List<DbElement>(); views[row.Item2] = view; }
                preview[row.Item2].Add(row.Item1.EleCopy(false));
            }
        }
        public View ActiveView2D { get { return IsPreview ? views.Values.FirstOrDefault() : document.ActiveView2D; } }
        public IEnumerable<View> GetViews(ViewFilter filter)
        {
            if (IsPreview) return views.Values;
            var source = document.GetViews(filter);
            return source == null ? Enumerable.Empty<View>() : source.Select(v => document.GetViewByUniqueId(v.UniqueId));
        }
        public View GetViewByUniqueId(string id) { return IsPreview ? views[id] : document.GetViewByUniqueId(id); }
        // 先在内存中替换整组连接，全部校核通过才改动宿主。原视图用于写入失败时还原。
        private sealed class PlacementBatch
        {
            internal readonly Dictionary<string,View> OriginalViews = new Dictionary<string,View>();
            internal readonly Dictionary<string,DbElement> Removed = new Dictionary<string,DbElement>();
            internal readonly Dictionary<string,(DbElement part,View view)> Added =
                new Dictionary<string,(DbElement part,View view)>();
        }
        private PlacementBatch batch;
        internal IEnumerable<DbElement> PendingNodes => batch.Added.Values.Select(e => e.part);
        internal void BeginPlacement()
        {
            if (batch != null) throw new InvalidOperationException("正在布置连接。");
            batch = new PlacementBatch();
        }
        internal void DiscardPlacement()
        {
            if (batch != null)
                foreach (string id in batch.Added.Keys) nodeOwners.Remove(id);
            batch = null;
        }
        internal void CommitPlacement(bool refreshOwners = false, Action<int, string> progress = null)
        {
            var changes = batch ?? throw new InvalidOperationException("没有待布置的节点。");
            if (!IsPreview)
            {
                CommitToHost(changes, refreshOwners, progress);
                return;
            }
            batch = null;
            var removed = new List<DbElement>();
            var added = new List<DbElement>();
            try
            {
                foreach (var part in changes.Removed.Values)
                {
                    RemoveElement(part);
                    removed.Add(part);
                }
                foreach (var entry in changes.Added.Values)
                {
                    AddElement(entry.part,entry.view);
                    added.Add(entry.part);
                }
                foreach (var part in removed) nodeOwners.Remove(part.UniqueId);
            }
            catch(Exception error)
            {
                var failed = new List<string>();
                foreach (var part in added.AsEnumerable().Reverse())
                    try { RemoveElement(part); } catch { failed.Add(part.UniqueId); }
                foreach (var part in removed)
                    try { AddElement(part,changes.OriginalViews[part.UniqueId]); } catch { failed.Add(part.UniqueId); }
                foreach (var id in changes.Added.Keys) nodeOwners.Remove(id);
                if (failed.Count > 0)
                    throw new InvalidOperationException("连接写入失败，以下构件未能恢复，请勿覆盖原文件。" + string.Join("、",failed),error);
                throw;
            }
        }
        public IEnumerable<DbElement> GetElements(View view)
        {
            IEnumerable<DbElement> current;
            if (!IsPreview) current = document.GetElements(view);
            else current = preview.TryGetValue(view.UniqueId, out var list) ? list.ToArray() : Enumerable.Empty<DbElement>();
            if (batch == null) return current;
            var rows = current.ToList();
            foreach (var part in rows)
                if (IsPlate(part) && !string.IsNullOrWhiteSpace(part.UniqueId))
                    batch.OriginalViews[part.UniqueId] = view;
            return rows.Where(e=>!batch.Removed.ContainsKey(e.UniqueId ?? ""))
                .Concat(batch.Added.Values.Where(a=>a.view.UniqueId==view.UniqueId).Select(a=>a.part)).ToArray();
        }
        public void AddElement(DbElement element, View view)
        {
            if(batch != null)
            {
                if(string.IsNullOrEmpty(element.UniqueId)) throw new InvalidOperationException("连接缺少构件编号。");
                batch.Added.Add(element.UniqueId,(element,view));
                return;
            }
            if (IsPreview) preview[view.UniqueId].Add(element); else document.AddElement(element, view);
        }
        public void AddElements(IEnumerable<DbElement> elements, View view)
        {
            if(batch != null) { foreach(var element in elements) AddElement(element,view); return; }
            if (IsPreview) preview[view.UniqueId].AddRange(elements); else document.AddElements(elements.ToList(), view);
        }
        public void RemoveElement(DbElement element)
        {
            if(batch != null)
            {
                if(batch.Added.Remove(element.UniqueId)) { nodeOwners.Remove(element.UniqueId);return; }
                if(!batch.OriginalViews.ContainsKey(element.UniqueId)) throw new InvalidOperationException("无法定位要更新的连接。");
                batch.Removed[element.UniqueId]=element;
                return;
            }
            if (IsPreview) { foreach (var list in preview.Values) list.RemoveAll(e => e.UniqueId == element.UniqueId); }
            else document.RemoveElement(element);
        }
        public void ModifyElement(DbElement element)
        {
            if (!IsPreview) document.GetType().GetMethod("ModifyElement")?.Invoke(document, new object[] { element });
        }
        public IReadOnlyList<DbElement> Elements
        {
            get { if (!IsPreview) throw new InvalidOperationException("仅供预计算使用。"); return preview.Values.SelectMany(x => x).ToList(); }
        }
    }
}
