using System;
using System.Collections.Generic;
using System.Linq;
using EB3DDB;
using EBAPI.Enums;
using GuiDB;
using System.Windows.Threading;

namespace Axisnetextr
{
    internal static class ConnectionPlacementUi
    {
        [ThreadStatic] private static long lastRender;
        [ThreadStatic] private static bool rendering;

        // 原生文档需要留在主线程。在短批次之间交还绘制机会，提交期间不分发新的点击命令。
        internal static void Render()
        {
            var dispatcher = Dispatcher.FromThread(System.Threading.Thread.CurrentThread);
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (rendering || dispatcher == null || dispatcher.HasShutdownStarted ||
                now - lastRender < System.Diagnostics.Stopwatch.Frequency / 12) return;
            rendering = true;
            try
            {
                lastRender = now;
                dispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
            }
            finally { rendering = false; }
        }
    }

    public sealed partial class ConnectionModelAccess
    {
        private static bool IsPlate(DbElement element)
            => element is EbLShapedPlate || element is EbStraightPlate || element is EbSlabPlate ||
                element is EbVerticalLPlate || element is EbCoverPlate;

        private sealed class PanelUpdate
        {
            internal DbElement Panel;
            internal Solid Original, Next;
            internal void Apply(Solid solid)
            {
                if (Panel is EbWallPanel wall) wall.PlacementBody = solid;
                else ((EbSlab)Panel).PlacementBody = solid;
            }
        }

        // 编辑窗口的每一次布置都在一个事务中。先在候选集合上扣槽，再一次性替换模型。
        private List<PanelUpdate> PrepareCuts(PlacementBatch changes, Action<int, string> progress)
        {
            var affected = new HashSet<string>(StringComparer.Ordinal);
            bool unknown = false;
            foreach (var plate in changes.Removed.Values.Concat(PendingNodes))
            {
                var ids = CompleteConnectionOwnership.Owners(plate);
                if (ids == null && !nodeOwners.TryGetValue(plate.UniqueId, out ids)) unknown = true;
                else affected.UnionWith(ids);
            }
            var views = new[] { ActiveView2D }.Concat(GetViews(ViewFilter.FloorView))
                .Where(v => v != null).GroupBy(v => v.UniqueId).Select(g => g.First());
            var hosts = new List<(DbElement panel, string floor)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stored = new Dictionary<string, List<DbElement>>();
            var common = new List<DbElement>();
            var openings = new Dictionary<string, List<DbElement>>();
            foreach (var view in views)
            {
                var holes = openings[view.UniqueId] = new List<DbElement>();
                foreach (var part in GetElements(view))
                {
                    if (part is EbWallHole) { holes.Add(part); continue; }
                    if (part is EbWallPanel || part is EbSlab)
                    {
                        if ((unknown || affected.Contains(part.UniqueId)) && seen.Add(part.UniqueId))
                            hosts.Add((part, view.UniqueId));
                        continue;
                    }
                    if (!IsPlate(part) || !seen.Add(part.UniqueId)) continue;
                    var ids = CompleteConnectionOwnership.Owners(part);
                    if (ids == null) { common.Add(part); continue; }
                    foreach (string id in ids)
                    {
                        if (!stored.TryGetValue(id, out var list)) stored.Add(id, list = new List<DbElement>());
                        list.Add(part);
                    }
                }
            }
            var updates = new List<PanelUpdate>();
            foreach (var host in hosts)
            {
                var panel = host.panel;
                var wall = panel as EbWallPanel;
                var slab = panel as EbSlab;
                var body = wall != null ? wall.BuildUncutSolid() : slab.BuildUncutSolid();
                if (body == null || body.IsEmpty()) throw new InvalidOperationException("无法生成构件实体 " + panel.UniqueId);
                IEnumerable<DbElement> cutters = common;
                if (stored.TryGetValue(panel.UniqueId, out var owned)) cutters = cutters.Concat(owned);
                if (wall != null) cutters = cutters.Concat(openings[host.floor]);
                var next = CompleteNativeQuantityEvaluator.CutModelPanel(panel, body, cutters);
                updates.Add(new PanelUpdate { Panel = panel, Next = next,
                    Original = wall != null ? wall.PlacementBody : slab.PlacementBody });
                progress?.Invoke(70 + 26 * updates.Count / hosts.Count, $"扣槽和钻孔  {updates.Count}/{hosts.Count}");
            }
            return updates;
        }

        private void CommitToHost(PlacementBatch changes, bool refreshOwners, Action<int, string> progress)
        {
            var remove = changes.Removed.Values.ToList();
            var add = changes.Added.Values.GroupBy(a => a.view.UniqueId)
                .ToDictionary(g => g.Key, g => g.Select(a => a.part).ToList());
            var changed = remove.Concat(PendingNodes).ToList();
            if (changed.Count == 0) { batch = null; return; }
            var views = changes.Added.Values.Select(a => a.view).Concat(remove.Select(e => changes.OriginalViews[e.UniqueId]))
                .GroupBy(v => v.UniqueId).Select(g => g.First()).ToList();
            var updates = refreshOwners ? PrepareCuts(changes, progress) : new List<PanelUpdate>();
            batch = null;
            progress?.Invoke(97, "写入节点");
            CompleteConnectionOwnership.DeferCutRefresh(changed, () =>
            {
                try
                {
                    if (remove.Count > 0) document.RemoveElements(remove);
                    foreach (var view in views)
                    {
                        if (add.TryGetValue(view.UniqueId, out var row)) document.AddElements(row, view);
                        var present = new HashSet<string>(document.GetElements(view).Where(IsPlate).Select(e => e.UniqueId));
                        if ((row != null && row.Any(p => !present.Contains(p.UniqueId))) ||
                            remove.Any(p => present.Contains(p.UniqueId)))
                            throw new InvalidOperationException("节点写入不完整，正在恢复原布置。");
                    }
                    foreach (var update in updates)
                    {
                        update.Apply(update.Next);
                        ModifyElement(update.Panel);
                    }
                    foreach (var part in remove) nodeOwners.Remove(part.UniqueId);
                }
                catch (Exception error)
                {
                    var failed = new List<string>();
                    foreach (var view in views)
                    {
                        try
                        {
                            var present = document.GetElements(view).Where(IsPlate).ToList();
                            var inserted = present.Where(e => changes.Added.ContainsKey(e.UniqueId)).ToList();
                            if (inserted.Count > 0) document.RemoveElements(inserted);
                            var ids = new HashSet<string>(present.Select(e => e.UniqueId));
                            var missing = remove.Where(e => changes.OriginalViews[e.UniqueId].UniqueId == view.UniqueId &&
                                !ids.Contains(e.UniqueId)).ToList();
                            if (missing.Count > 0) document.AddElements(missing, view);
                            var restored = new HashSet<string>(document.GetElements(view).Where(IsPlate).Select(e => e.UniqueId));
                            if (missing.Any(p => !restored.Contains(p.UniqueId)) || inserted.Any(p => restored.Contains(p.UniqueId)))
                                failed.Add(view.ViewName);
                        }
                        catch { failed.Add(view.ViewName); }
                    }
                    foreach (var update in updates)
                        try { update.Apply(update.Original); ModifyElement(update.Panel); }
                        catch { failed.Add(update.Panel.UniqueId); }
                    foreach (var id in changes.Added.Keys) nodeOwners.Remove(id);
                    if (failed.Count > 0)
                        throw new InvalidOperationException("以下楼层或构件未能恢复，请勿覆盖原文件。" + string.Join("、", failed), error);
                    throw;
                }
            });
        }
    }
}
