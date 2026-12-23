using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using GuiDB;
using Newtonsoft.Json;

namespace Axisnetextr
{
    /// <summary>Persist native cutting ownership. New complete panels ignore
    /// unrelated legacy connectors, and tagged connectors cut their actual
    /// owners only, including after project save/reopen.</summary>
    public static class CompleteConnectionOwnership
    {
        private const string Prefix="complete-owner-v1:";
        private const string JointOwners = "|joint-owners-v1:";
        public const string SchemePrefix="complete:";

        internal static string JointSignature(string layout, IEnumerable<string> ids)
        {
            var owners = ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToArray();
            if (owners.Length == 0) throw new InvalidOperationException("复合节点缺少归属构件。");
            return layout + JointOwners + JsonConvert.SerializeObject(owners);
        }

        internal static string LayoutOnly(string signature)
        {
            int split = (signature ?? "").LastIndexOf(JointOwners, StringComparison.Ordinal);
            return split < 0 ? signature : signature.Substring(0, split);
        }
        private static readonly ConditionalWeakTable<DbElement,object> deferredCutRefresh=new ConditionalWeakTable<DbElement,object>();
        private static readonly object deferredMarker=new object();

        internal static bool IsCutRefreshDeferred(DbElement node)
            =>deferredCutRefresh.TryGetValue(node,out _);

        // The complete application rebuilds and verifies all owners after insertion.
        // Scope the SDK callback suppression to these exact transient instances.
        internal static void DeferCutRefresh(IReadOnlyList<DbElement> nodes,Action write)
        {
            int registered=0;
            try
            {
                for(;registered<nodes.Count;registered++)deferredCutRefresh.Add(nodes[registered],deferredMarker);
                write();
            }
            finally
            {
                while(registered>0)deferredCutRefresh.Remove(nodes[--registered]);
            }
        }
        private static bool Connection(DbElement e){return e is EbStraightPlate||e is EbLShapedPlate||e is EbSlabPlate||e is EbVerticalLPlate||e is EbCoverPlate;}
        public static void Stamp(DbElement node,IEnumerable<string> owners)
        {
            var ids=owners.Distinct().OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            if(ids.Length==0||ids.Any(string.IsNullOrWhiteSpace))throw new InvalidOperationException("连接切削归属不完整。");
            var field=node.GetType().GetProperty("LayoutSignature");
            if(!Connection(node)||field==null||!field.CanWrite)throw new InvalidOperationException("连接模板不能持久化切削归属。");
            field.SetValue(node,Prefix+JsonConvert.SerializeObject(ids),null);
        }
        public static HashSet<string> Owners(DbElement node)
        {
            string text = Convert.ToString(node.GetType().GetProperty("LayoutSignature")?.GetValue(node,null)) ?? "";
            int start = text.LastIndexOf(JointOwners, StringComparison.Ordinal);
            if (start >= 0) start += JointOwners.Length;
            else if (text.StartsWith(Prefix, StringComparison.Ordinal)) start = Prefix.Length;
            else return null;
            var ids = JsonConvert.DeserializeObject<string[]>(text.Substring(start));
            if(ids==null||ids.Length==0||ids.Any(string.IsNullOrWhiteSpace))throw new InvalidOperationException("连接切削归属数据损坏。");
            return new HashSet<string>(ids,StringComparer.Ordinal);
        }
        public static bool AppliesTo(DbElement node,DbElement panel)
        {
            if(!Connection(node))return true;
            var owners=Owners(node);
            if(owners!=null)return owners.Contains(panel.UniqueId);
            if(panel is EbWallPanel)
            {
                string wall=(node as EbVerticalLPlate)?.LayoutSourceWallUid ?? (node as EbCoverPlate)?.LayoutSourceWallUid ??
                    (node as EbStraightPlate)?.LayoutSourceWallUid;
                string upper=(node as EbVerticalLPlate)?.LayoutUpperWallUid ?? (node as EbCoverPlate)?.LayoutUpperWallUid ??
                    (node as EbStraightPlate)?.LayoutUpperWallUid;
                if(!string.IsNullOrEmpty(wall) && panel.UniqueId!=wall && panel.UniqueId!=upper)return false;
            }
            string scheme=panel is EbWallPanel?((EbWallPanel)panel).SlicingSchemeId:panel is EbSlab?((EbSlab)panel).SlicingSchemeId:"";
            return !(scheme??"").StartsWith(SchemePrefix,StringComparison.Ordinal);
        }
    }
}
