using System;
using System.Collections.Generic;
using System.Globalization;

namespace Axisnetextr
{
    // Initial comparison assumptions, not quotations or measured production rates.
    // Details and public input references: docs/经济参考价与复查_20261004.md.
    public static class SlicingReferencePrices
    {
        public const string Prefix="参考估算";
        private static readonly Dictionary<string,decimal> Prices=new Dictionary<string,decimal>
        {
            {"wall-work",350m},{"slab-work",250m},{"wall-type",1500m},{"slab-type",1000m},
            {"wall-joint",60m},{"slab-joint",40m},{"node-L",120m},{"node-straight",100m},{"node-slab",100m}
        };
        private static readonly Dictionary<string,decimal> Parts=new Dictionary<string,decimal>
        {
            {"EbCoverPlate",60m},{"EbVerticalLPlate",120m},{"EbStraightPlate",100m},{"EbSlabPlate",100m}
        };
        public static void Fill(SlicingQuote quote)
        {
            if(quote==null||quote.Price.HasValue)return;
            decimal price;
            string assumption;
            if(Prices.TryGetValue(quote.Key??"",out price))
                assumption="人工按300元/工日（8小时）作概算基准，工时、材料与加工为模板假设；非该项目实时报价";
            else if((quote.Key??"").StartsWith("assembly:",StringComparison.Ordinal))
            {
                price=0;
                foreach(var part in quote.Key.Substring(9).Split('+'))
                {
                    var pieces=part.Split('×');int count;decimal unit;
                    if(pieces.Length!=2||!Parts.TryGetValue(pieces[0],out unit)||!int.TryParse(pieces[1],NumberStyles.None,CultureInfo.InvariantCulture,out count)||count<=0||count>100)return;
                    price+=count*unit;
                }
                if(price<=0)return;
                assumption="按组内单片连接估算相加，单片已含配套螺栓与安装；不重复计费，非节点实测报价";
            }
            else return; // Never price an unknown connection type as zero.
            quote.Price=price;
            quote.Source=Prefix+" v2026-10-04（通用，可修改）："+assumption+"。人工参考：宁夏工程造价2026年第1期 https://jst.nx.gov.cn/ztzl/gczj/202603/P020260327306253009287.pdf";
        }
    }
}
