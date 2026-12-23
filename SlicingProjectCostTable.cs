using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class SlicingProjectCostInputs
    {
        public Dictionary<string,decimal> UnitPriceOverrides { get; set; } = new Dictionary<string,decimal>();
        public decimal? AccountingAreaM2 { get; set; }
        public decimal? RebarTon { get; set; }
        public decimal? DesignRmb { get; set; }
        public decimal? WallMoldTonPerType { get; set; }
        public decimal? SlabMoldTonPerType { get; set; }
        public decimal? MoldSteelTon { get; set; }
        public decimal? MoldSteelKgPerM2 { get; set; }
        public decimal? ConnectionSteelDensityTonM3 { get; set; } = 7.85m;
        public decimal? RecoveredMoldTon { get; set; }
        public decimal? MoldTransportTrips { get; set; }
        public decimal? MoldMaintenanceCycles { get; set; }
        public decimal? MoldRecoveryPercent { get; set; }
        public decimal? TransportPricedM3 { get; set; }
        public bool? TransportByTrip { get; set; }
        internal bool UsesTripTransport => TransportByTrip??!TransportPricedM3.HasValue;
        public string AccountingAreaSource { get; set; }
    }

    internal static class SlicingProjectCostTable
    {
        internal const decimal ReferenceBuildingAreaM2=3774.84m;
        private const decimal ReferenceMoldTotalTon=4m*42m;
        internal const decimal ReferenceMoldSteelTonPerM2=ReferenceMoldTotalTon/ReferenceBuildingAreaM2;
        internal const string ReferenceMoldSteelBasis="按原项目 4 套 × 42 t ÷ 3774.84 m² 建筑面积折算，各方案采用同一用钢量";
        internal const decimal PlainSteelDensityTonM3=7.85m;
        private const decimal ReferenceMoldTruckCapacityTon=28m;
        private const decimal ConcreteAndLaborTax=.03m;
        private const decimal ManagementTax=.06m;
        private const decimal MoldAndTransportTax=.09m;
        private const decimal OtherMaterialTax=.13m;
        internal static string DisplayNumber(string number)
        {
            if(number=="6"||number?.StartsWith("6.",StringComparison.Ordinal)==true)return "5"+number.Substring(1);
            if(number?.StartsWith("7.",StringComparison.Ordinal)==true)return "6"+number.Substring(1);
            return number;
        }
        internal sealed class Rate
        {
            public string Number { get; set; }
            public string Label { get; set; }
            public string Unit { get; set; }
            public decimal UnitPrice { get; set; }
            public string Basis { get; set; }
            public string ReferenceContent { get; set; }
            public decimal? ReferencePerM2 { get; set; }
            public string ProjectField { get; set; }
        }

        private static Rate Row(string number,string name,string unit,decimal price,string basis,string reference=null,
            decimal? referencePerM2=null,string projectField=null)
            =>new Rate{Number=number,Label=name,Unit=unit,UnitPrice=price,Basis=basis,ReferenceContent=reference,
                ReferencePerM2=referencePerM2,ProjectField=projectField};

        internal static readonly Rate[] Rates={
            Row("2.1","混凝土","m³",304.83m*0.80m,"304.83 元/m³ 下浮 20%。本项目取模型净体积。","0.46 m³/m²",112.18m),
            Row("2.2","钢筋","t",3293.51m,"本项目有清单时按吨覆盖。","51 kg/m²",167.97m,nameof(SlicingProjectCostInputs.RebarTon)),
            Row("2.3","连接钢板","t",3500.28m+1500m+100m,"模型钢板净体积 × 计重密度。单价含加工和钢板运输。"),
            Row("2.4","螺栓","套",7.50m,"同一节点同一构件的对穿孔每对计一套，单独孔位各计一套。","9.50 套/m²",71.25m),
            Row("2.6","生产辅材","m²",50m,"项目计价面积",null,50m),
            Row("2.7","安装辅材","m²",40m,"项目计价面积",null,40m),
            Row("3.1a","模具材料","t",3500.28m,"默认按项目计价面积折算，可采用已核总量或各方案模具展开面积计算。",null,null,nameof(SlicingProjectCostInputs.MoldSteelTon)),
            Row("3.1b","模具加工","t",2500m,"采用模具材料的同一吨数。"),
            Row("3.2","模具运输","车次",3500m,"原项目 168 t ÷ 6 车折算 28 t/车。模具吨数除以 28 后向上取整。",null,null,nameof(SlicingProjectCostInputs.MoldTransportTrips)),
            Row("3.3","使用维保","次",150m,"默认每件预制板一模次，按候选板块数量合计。",null,null,nameof(SlicingProjectCostInputs.MoldMaintenanceCycles)),
            Row("3.4","回收抵减","t",-625m,"默认按本次新增模具钢材重量回收，可覆盖实际回收重量。",null,null,nameof(SlicingProjectCostInputs.RecoveredMoldTon)),
            Row("4.1","生产人工","m³",700m,"与混凝土采用同一体积。","1.00 × 混凝土含量",322m),
            Row("4.2","安装人工","m³",500m,"与混凝土采用同一体积。","1.00 × 混凝土含量",230m),
            Row("4.3","蒸养人工","m²",15m,"项目计价面积",null,15m),
            Row("6.1","管理费","元基数",0.02m,"以材料、模具和人工费之和为基数。","2%"),
            Row("6.2","构件运输","m³",50m,"可填本项目计价体积。留空沿用本行 1.00 m³/m²。","1.00 m³/m²",50m,nameof(SlicingProjectCostInputs.TransportPricedM3)),
            Row("6.3","不可预见费","元基数",0.015m,"与管理费采用同一基数。","1.5%")};

        internal static IReadOnlyList<string> Missing(SlicingProjectCostInputs inputs)
        {
            var issues=new List<string>();
            if(!(inputs.AccountingAreaM2>0))issues.Add("项目计价面积须大于 0 m²");
            foreach(var rate in Rates.Where(r=>r.ProjectField!=null))
                if((decimal?)typeof(SlicingProjectCostInputs).GetProperty(rate.ProjectField).GetValue(inputs)<0)
                    issues.Add(rate.Label+"的项目用量不能为负");
            if(inputs.MoldSteelKgPerM2<0)issues.Add("模具单位展开面积用钢量不能为负");
            if(inputs.ConnectionSteelDensityTonM3<=0)issues.Add("连接钢板计重密度须为正数");
            if(inputs.UnitPriceOverrides!=null)
                foreach(var price in inputs.UnitPriceOverrides)
                    if(!price.Key.StartsWith("5.",StringComparison.Ordinal)&&
                        (!Rates.Any(r=>r.Number==price.Key)||(price.Key=="3.4"?price.Value>0:price.Value<0)))
                        issues.Add("项目报价单价无效，项目编号 "+price.Key);
            return issues;
        }

        internal static decimal UnitPrice(SlicingProjectCostInputs inputs,Rate rate)
            =>inputs.UnitPriceOverrides!=null&&inputs.UnitPriceOverrides.TryGetValue(rate.Number,out var value)?value:rate.UnitPrice;

        private static decimal Money(decimal value)=>Math.Round(value,2,MidpointRounding.AwayFromZero);

        internal static JObject SearchCostFloor(SlicingProjectCostInputs inputs,IEnumerable<SlicingCrane> cranes)
            =>SearchCostFloorWithConnections(inputs,null);

        internal static JObject SearchCostFloorWithConnections(SlicingProjectCostInputs inputs,SlicingNodeDimensions nodes)
        {
            if(Missing(inputs).Count>0)return new JObject{["fixed_rmb"]=0,["per_panel_rmb"]=0};
            var minimum=JObject.FromObject(inputs).ToObject<SlicingProjectCostInputs>();
            minimum.MoldMaintenanceCycles=inputs.MoldMaintenanceCycles??0;
            var resources=new SlicingResourceResult();
            var empty=Array.Empty<SlicingCargo>();
            decimal Price(string number)=>UnitPrice(inputs,Rates.Single(r=>r.Number==number));
            decimal moldRate=inputs.MoldSteelKgPerM2.GetValueOrDefault()/1000*(Price("3.1a")+Price("3.1b")+Price("3.4"));
            bool fixedMold=!inputs.MoldSteelKgPerM2.HasValue;
            var estimate=fixedMold?Estimate(minimum,0,0,0,resources,empty):null;
            decimal includedVariableMoldTrips=0;
            if((string)estimate?["state"]!="comparable")
            {
                // Positive area-based steel requires a first trip unless a fixed
                // count is configured. A fixed recovery may offset this expense.
                decimal trips=inputs.MoldTransportTrips??1m;
                if(inputs.MoldSteelKgPerM2>0&&!inputs.RecoveredMoldTon.HasValue&&moldRate>=0&&Money(trips*Price("3.2"))>=.02m)
                    includedVariableMoldTrips=trips;
                minimum.MoldSteelKgPerM2=null;
                minimum.MoldSteelTon=0;
                minimum.MoldTransportTrips=includedVariableMoldTrips;
                minimum.MoldMaintenanceCycles=0;
                minimum.RecoveredMoldTon=0;
                estimate=Estimate(minimum,0,0,0,resources,empty);
                fixedMold=false;
            }
            bool comparable=(string)estimate["state"]=="comparable";
            bool certifyVariableMold=comparable&&(decimal?)estimate["total_rmb"]>=.02m&&!fixedMold&&inputs.MoldSteelKgPerM2.HasValue&&
                !inputs.RecoveredMoldTon.HasValue&&moldRate>=0;
            decimal baseline=(decimal?)estimate["total_rmb"]??0;
            decimal fees=Price("6.1")*(1+ManagementTax)+Price("6.3");
            decimal moldFactor=1+fees+MoldAndTransportTax;
            // Each of two fee and four tax lines can lose one cent between rounded quotes.
            // Management-fee rounding also carries through to its tax. Mold rounding scales with its uplift.
            decimal upliftAllowance=.07m+(certifyVariableMold?.02m*moldFactor:0);
            bool applyUplift=comparable&&baseline>=upliftAllowance;
            return new JObject
            {
                // Up to half a cent per mold material, processing and recovery row is lost at quote rounding.
                ["fixed_rmb"]=applyUplift?baseline-upliftAllowance:Math.Max(0,baseline-(certifyVariableMold?.02m:0)),
                ["variable_mold_transport_minimum_trips"]=includedVariableMoldTrips,
                ["variable_cost_factors"]=applyUplift?new JObject{
                    ["concrete_and_labor"]=1+fees+ConcreteAndLaborTax,["connection"]=1+fees+OtherMaterialTax,
                    ["mold"]=moldFactor,["transport"]=1+MoldAndTransportTax
                }:null,
                ["per_panel_rmb"]=(fixedMold||certifyVariableMold)&&!inputs.MoldMaintenanceCycles.HasValue
                    ?Math.Floor(100*Price("3.3"))/100:0,
                ["concrete_and_labor_rates_rmb_per_m3"]=new JArray(comparable?new[]{Price("2.1"),Price("4.1"),Price("4.2")}:Array.Empty<decimal>()),
                ["ordinary_seam_rmb_per_node"]=comparable&&nodes!=null?new JObject{
                    ["wall"]=OrdinaryNodeFloor(nodes.VerticalWidth,nodes.VerticalHeight,nodes,4,Price("2.3"),Price("2.4"),inputs),
                    ["slab"]=nodes.SlabBoltCount==2||nodes.SlabBoltCount==4?
                        OrdinaryNodeFloor(2*nodes.SlabWidth,nodes.SlabHeight,nodes,2*nodes.SlabBoltCount,Price("2.3"),Price("2.4"),inputs):0
                }:new JObject(),
                ["mold_floor_rmb_per_m2"]=certifyVariableMold?moldRate:0,
                ["mold_search_rmb_per_m2"]=inputs.MoldSteelKgPerM2.GetValueOrDefault()/1000*
                    Math.Max(0,Price("3.1a")+Price("3.1b")+(inputs.RecoveredMoldTon.HasValue?0:Price("3.4"))),
                ["mold_search_maintenance_rmb_per_panel"]=inputs.MoldMaintenanceCycles.HasValue?0:Price("3.3"),
                ["basis"]=fixedMold?"项目保底费用含已知模具净费，未指定模次时另计每板最低维保费":
                    certifyVariableMold?"按尺寸共模计材料与加工，扣除随用钢回收和舍入余量，另计维保下界":
                    "项目保底费用对未确定的模具收支采用保守下界"
            };
        }

        private static decimal OrdinaryNodeFloor(double width,double height,SlicingNodeDimensions nodes,int holesPerFace,
            decimal steelRate,decimal boltRate,SlicingProjectCostInputs inputs)
        {
            if(new[]{width,height,nodes.PlateThickness,nodes.BoltDiameter}.Any(value=>!StructuralLayoutWorkflow.Finite(value)||value<=0))return 0;
            // Both faces are mandatory; even if all opposite holes are paired,
            // there are at least as many physical bolts as holes on one plate.
            // A zero slab gap conservatively omits some steel across the seam.
            decimal onePlate;
            try{onePlate=CompleteNativeDetailGateway.ProjectedFlatSteelVolume(width*height,nodes.PlateThickness,nodes.BoltDiameter,holesPerFace);}
            catch(InvalidOperationException){return 0;}
            decimal steel=2*onePlate*(inputs.ConnectionSteelDensityTonM3??PlainSteelDensityTonM3)*steelRate;
            return (Math.Floor(steel*100)+Math.Floor(holesPerFace*boltRate*100))/100;
        }

        internal static decimal EstimateReferenceMoldSteelTon(decimal area)=>area*ReferenceMoldTotalTon/ReferenceBuildingAreaM2;

        internal static void FillModelArea(SlicingProjectCostInputs inputs,JObject source)
        {
            if(inputs.AccountingAreaM2.HasValue||!(source?["source_elements"] is JArray elements))return;
            var footprints=new List<(string Floor,double Left,double Right,double Bottom,double Top)>();
            foreach(var slab in elements.Where(e=>(string)e["Kind"]=="slab"))
            {
                if(!(slab["Geometry"] is JArray g)||g.Count<12)return;
                var px=Enumerable.Range(0,4).Select(i=>(double)g[3*i]).ToArray();
                var py=Enumerable.Range(0,4).Select(i=>(double)g[3*i+1]).ToArray();
                if(px.Any(v=>!StructuralLayoutWorkflow.Finite(v))||py.Any(v=>!StructuralLayoutWorkflow.Finite(v)))return;
                var f=(Floor:(string)slab["FloorId"],Left:px.Min(),Right:px.Max(),Bottom:py.Min(),Top:py.Max());
                double polygon=0;
                for(int i=0;i<4;i++){int next=(i+1)%4;polygon+=(px[i]-f.Left)*(py[next]-f.Bottom)-(px[next]-f.Left)*(py[i]-f.Bottom);}
                double area=(f.Right-f.Left)*(f.Top-f.Bottom);
                if(area<=0||Math.Abs(Math.Abs(polygon)/2-area)>1e-4)return;
                if(footprints.Any(r=>r.Floor==f.Floor&&Math.Min(r.Right,f.Right)-Math.Max(r.Left,f.Left)>1e-6&&
                    Math.Min(r.Top,f.Top)-Math.Max(r.Bottom,f.Bottom)>1e-6))return;
                footprints.Add(f);
            }
            if(footprints.Count==0)return;
            inputs.AccountingAreaM2=Math.Round((decimal)footprints.Sum(f=>(f.Right-f.Left)*(f.Top-f.Bottom)/1e6),6);
            inputs.AccountingAreaSource="按模型源楼板平面投影合计暂作分摊面积";
        }

        internal static JArray MoldGroups(IEnumerable<SlicingCargo> cargo)
        {
            decimal Mm(double v)=>Math.Round((decimal)v,6);
            return new JArray(cargo.GroupBy(p=>new {p.Kind,
                Length=Mm(p.Kind=="楼板"?p.LongSideMm:p.PanelLengthMm),
                Other=Mm(p.Kind=="楼板"?p.ShortSideMm:p.PanelHeightMm),Thickness=Mm(p.ThicknessMm)})
                .OrderBy(g=>g.Key.Kind,StringComparer.Ordinal).ThenBy(g=>g.Key.Length).ThenBy(g=>g.Key.Other).ThenBy(g=>g.Key.Thickness)
                .Select(g=>new JObject{["category"]=g.Key.Kind,["length_mm"]=g.Key.Length,["height_or_width_mm"]=g.Key.Other,
                    ["thickness_mm"]=g.Key.Thickness,["mold_sets"]=1,["board_count"]=g.Count(),
                    ["formwork_area_m2"]=(g.Key.Length*g.Key.Other+2*(g.Key.Length+g.Key.Other)*g.Key.Thickness)/1000000m}));
        }

        internal static JObject Estimate(SlicingProjectCostInputs inputs,decimal concreteM3,decimal steelM3,
            int bolts,SlicingResourceResult resources,IReadOnlyList<SlicingCargo> cargo)
            =>EstimateWithMoldCargo(inputs,concreteM3,steelM3,bolts,resources,cargo,cargo);

        internal static JObject EstimateWithMoldCargo(SlicingProjectCostInputs inputs,decimal concreteM3,decimal? steelM3,
            int? bolts,SlicingResourceResult resources,IReadOnlyList<SlicingCargo> cargo,IReadOnlyList<SlicingCargo> moldCargo,
            bool incompleteConnections=false)
        {
            var missing=Missing(inputs);
            if(missing.Count>0)return new JObject{["state"]="pending",["missing"]=new JArray(missing)};
            decimal area=inputs.AccountingAreaM2.Value;
            var molds=MoldGroups(moldCargo);
            decimal formworkArea=molds.Sum(m=>(decimal)m["formwork_area_m2"]);
            bool referenceMold=!inputs.MoldSteelKgPerM2.HasValue&&!inputs.MoldSteelTon.HasValue;
            decimal moldTon=inputs.MoldSteelKgPerM2.HasValue?formworkArea*inputs.MoldSteelKgPerM2.Value/1000:
                inputs.MoldSteelTon??EstimateReferenceMoldSteelTon(area);
            string moldBasis=referenceMold?ReferenceMoldSteelBasis:inputs.MoldSteelKgPerM2.HasValue?
                "同类别同尺寸共用一套。按该方案的模具展开面积乘项目用钢指标":"各方案采用项目已核模具用钢总量";
            var amounts=new Dictionary<string,decimal>();var items=new JArray();
            var referenceRows=new JArray();var unpriced=new JArray();
            void Add(Rate rate,decimal? quantity,string basis=null,decimal? vehicleRate=null)
            {
                decimal price=vehicleRate??UnitPrice(inputs,rate);
                bool reference=!quantity.HasValue&&rate.ReferencePerM2.HasValue || basis=="原表含量折算" || basis==ReferenceMoldSteelBasis;
                decimal? amount=quantity.HasValue?Money(price*quantity.Value):rate.ReferencePerM2.HasValue?Money(rate.ReferencePerM2.Value*area):(decimal?)null;
                amounts.Add(rate.Number,amount.GetValueOrDefault());
                if(reference)referenceRows.Add(rate.Number);
                if(!amount.HasValue)unpriced.Add(rate.Label);
                items.Add(new JObject{["Number"]=rate.Number,["Label"]=rate.Label,["Unit"]=rate.Unit,["UnitPrice"]=price,
                    ["PriceSource"]=vehicleRate.HasValue?resources.TruckSource??"项目车型报价":
                        inputs.UnitPriceOverrides?.ContainsKey(rate.Number)==true?"项目填报":"参考报价或设备参数",
                    ["ReferenceContent"]=rate.ReferenceContent,["ReferencePerM2"]=rate.ReferencePerM2,
                    ["Quantity"]=quantity,["Amount"]=amount,["AmountPerM2"]=amount.HasValue?Money(amount.Value/area):(decimal?)null,
                    ["Basis"]=basis??(quantity.HasValue?rate.Basis:reference?"原表税前合价 × 项目分摊面积":"原表及项目均未提供金额")});
            }
            bool referenceRebar=!inputs.RebarTon.HasValue;
            bool referenceTransport=!inputs.TransportPricedM3.HasValue;
            decimal recover=inputs.RecoveredMoldTon??moldTon;
            var quantities=new Dictionary<string,decimal?>{
                ["2.1"]=concreteM3,["2.2"]=inputs.RebarTon??area*.051m,
                ["2.3"]=steelM3*(inputs.ConnectionSteelDensityTonM3??PlainSteelDensityTonM3),["2.4"]=bolts,
                ["2.6"]=area,["2.7"]=area,["3.1a"]=moldTon,["3.1b"]=moldTon,["3.2"]=inputs.MoldTransportTrips??
                    Math.Ceiling(moldTon/ReferenceMoldTruckCapacityTon),
                ["3.3"]=inputs.MoldMaintenanceCycles??cargo.Count,["3.4"]=recover,
                ["4.1"]=concreteM3,["4.2"]=concreteM3,["4.3"]=area};
            foreach(var rate in Rates.Where(r=>!r.Number.StartsWith("6.",StringComparison.Ordinal)))
            {
                string basis=rate.Number=="2.2"&&referenceRebar?"原表含量折算":null;
                if(rate.Number=="3.1a"||rate.Number=="3.1b")basis=moldBasis;
                Add(rate,quantities[rate.Number],basis);
            }
            decimal baseAmount=amounts.Values.Sum();
            foreach(var rate in Rates.Where(r=>r.Number.StartsWith("6.",StringComparison.Ordinal)))
            {
                if(rate.Number=="6.2"&&inputs.UsesTripTransport)
                    Add(Row("6.2",rate.Label,"车次",resources.TripPrice,"装载估算车次乘所选车型每车次报价"),
                        resources.Trips,vehicleRate:resources.TripPrice);
                else Add(rate,rate.Number=="6.2"?(inputs.TransportPricedM3??area):baseAmount,
                    rate.Number=="6.2"&&referenceTransport?"原表含量折算":null);
            }
            decimal beforeTax=amounts.Values.Sum();
            Func<string,decimal> section=number=>amounts.Where(r=>r.Key.StartsWith(number+".",StringComparison.Ordinal)).Sum(r=>r.Value);
            decimal concrete=amounts["2.1"],material=section("2"),mold=section("3"),labor=section("4");
            Add(Row("6.4a","劳务与混凝土税金","元基数",ConcreteAndLaborTax,"表中约定 3%"),labor+concrete);
            Add(Row("6.4b","管理费税金","元基数",ManagementTax,"表中约定 6%"),amounts["6.1"]);
            Add(Row("6.4c","模具及构件运输税金","元基数",MoldAndTransportTax,"以模具净额与构件运输费之和为基数，按 9% 计算。"),mold+amounts["6.2"]);
            Add(Row("6.4d","其他材料税金","元基数",OtherMaterialTax,"表中约定 13%"),material-concrete);
            decimal tax=amounts.Values.Sum()-beforeTax,total=beforeTax+tax;
            if(mold<0||total<0)return new JObject{["state"]="pending",["reason"]="回收抵减超过模具费用，请核对用钢与回收口径。"};
            var sections=new JObject{["材料费"]=material,["模具费"]=mold,["人工费"]=labor,
                ["综合费用（税前）"]=section("6")-tax,["税金"]=tax};
            if(incompleteConnections)unpriced.Add("未完成计量的连接钢板及螺栓");
            bool partial=incompleteConnections||!steelM3.HasValue||!bolts.HasValue;
            return new JObject{["state"]=partial?"partial":"comparable",["scope"]="project_cost_table",
                ["total_rmb"]=partial?(decimal?)null:total,["priced_subtotal_rmb"]=partial?(decimal?)total:null,["missing"]=unpriced.DeepClone(),
                ["reference_building_area_m2"]=ReferenceBuildingAreaM2,["mold_groups"]=molds,["mold_formwork_area_m2"]=formworkArea,
                ["mold_steel_ton"]=moldTon,["mold_steel_basis"]=moldBasis,
                ["mold_steel_reference_kg_per_building_m2"]=referenceMold?(decimal?)(1000*ReferenceMoldSteelTonPerM2):null,
                ["before_tax_rmb"]=beforeTax,["tax_rmb"]=tax,["accounting_area_m2"]=area,["accounting_area_source"]=inputs.AccountingAreaSource,
                ["reference_rows"]=referenceRows,["unpriced_items"]=unpriced,["before_tax_rmb_per_m2"]=Money(beforeTax/area),
                ["after_tax_rmb_per_m2"]=Money(total/area),["sections_rmb"]=sections,
                ["tax_basis_note"]="税率按项目报价表。不可预见费按预算预留计入税前，未分配到税目。",
                ["selected"]=new JObject{["Resources"]=JObject.FromObject(resources),["Items"]=items}};
        }
    }
}
