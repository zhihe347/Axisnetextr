using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public partial class PlugIn_SlicingPanel
    {
        private sealed class QuoteLine
        {
            public string Number { get; set; }
            public string Label { get; set; }
            public string Section { get; set; }
            public string Unit { get; set; }
            public decimal? Quantity { get; set; }
            public decimal? UnitPrice { get; set; }
            public decimal? Amount { get; set; }
            public decimal? AmountPerM2 { get; set; }
            public string Basis { get; set; }
            public bool IsPending => !Amount.HasValue;
            public bool IsCredit => Amount<0;
            public string QuantityUnit => Unit=="元基数"?"元（基数）":Unit;
            public string RateText => !UnitPrice.HasValue?"—":Unit=="元基数"?UnitPrice.Value.ToString("0.##%"):
                Number=="2.5"?"按填报金额":UnitPrice.Value.ToString("#,0.######")+(string.IsNullOrWhiteSpace(Unit)?" 元":" 元/"+Unit);
            public string Equation
            {
                get
                {
                    if(!Amount.HasValue)return "待核金额";
                    string amount=$"{Amount.Value:N2} 元";
                    if(Number=="2.5")return "项目填报金额 "+amount;
                    if(!Quantity.HasValue||!UnitPrice.HasValue||
                        Math.Round(Quantity.Value*UnitPrice.Value,2,MidpointRounding.AwayFromZero)!=Math.Round(Amount.Value,2,MidpointRounding.AwayFromZero))
                        return "本行合价 "+amount;
                    string quantity=Unit=="元基数"?$"{Quantity.Value:N2} 元计费基数":$"{Quantity.Value:#,0.######} {Unit}";
                    return $"{quantity} × {RateText} = {amount}";
                }
            }
        }

        private static readonly string[] ProjectQuoteSections={"材料费","模具费（净额）","人工费","场地费","构件运输","管理及预留","税金"};

        private static string QuoteSection(string number,bool legacyLiftingCost)
        {
            switch(number?.Split('.')[0])
            {
                case "2":return ProjectQuoteSections[0];
                case "3":return ProjectQuoteSections[1];
                case "4":return legacyLiftingCost?"人工及吊装":ProjectQuoteSections[2];
                case "5":return ProjectQuoteSections[3];
                case "6":return number=="6.2"?ProjectQuoteSections[4]:number.StartsWith("6.4",StringComparison.Ordinal)?ProjectQuoteSections[6]:ProjectQuoteSections[5];
                default:return "其他费用";
            }
        }

        internal static Window CreateCostDetailsWindow(string name,JObject quote,SlicingCostEstimate estimate,string technicalDetails,bool integer,
            string pricingStatus=null)
        {
            bool trial=pricingStatus!=null;
            bool project=(string)quote?["scope"]=="project_cost_table"||trial&&quote==null;
            bool legacyLiftingCost=quote?["sections_rmb"]?["人工费及另计现场吊车"]!=null;
            bool currentNumbering=project&&quote?["sections_rmb"]?["场地费"]==null;
            var rows=new List<QuoteLine>();
            if(quote?["selected"]?["Items"] is JArray items)
                foreach(var item in items.OfType<JObject>())
                {
                    var number=(string)item["Number"];
                    bool areaAllocation=project&&item["Quantity"]?.Type==JTokenType.Null&&(decimal?)item["ReferencePerM2"]!=null;
                    rows.Add(new QuoteLine{Number=currentNumbering?SlicingProjectCostTable.DisplayNumber(number):number,
                        Label=(string)item["Label"],Section=project?QuoteSection(number,legacyLiftingCost):null,
                        Quantity=areaAllocation?(decimal?)quote["accounting_area_m2"]:(decimal?)item["Quantity"],Unit=areaAllocation?"m²":(string)item["Unit"],
                        UnitPrice=areaAllocation?(decimal?)item["ReferencePerM2"]:(decimal?)item["Quantity"]==null?null:(decimal?)item["UnitPrice"],
                        Amount=(decimal?)item["Amount"],AmountPerM2=(decimal?)item["AmountPerM2"],Basis=(string)(item["Basis"]??item["QuantityBasis"])});
                }
            else if(estimate?.Items!=null)
                rows.AddRange(estimate.Items.Where(i=>i!=null).Select(i=>new QuoteLine{Label=i.Label,Quantity=i.Quantity,Unit=i.Unit,UnitPrice=i.UnitPrice,
                    Amount=i.Amount,Basis=i.QuantityBasis}));
            if(rows.Count==0&&!trial)return null;

            var window=new Window{Title="计价明细（"+name+"）",Width=1320,Height=840,MinWidth=970,MinHeight=640,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            WorkflowUi.Apply(window);
            var tabs=new TabControl{Margin=new Thickness(14)};window.Content=tabs;
            var content=new DockPanel{Margin=new Thickness(12,10,12,12),Background=Brushes.White};
            tabs.Items.Add(new TabItem{Header="计价表与费用构成",Content=content});
            tabs.Items.Add(new TabItem{Header=integer?"工程校核与计算记录":"计算记录",Content=new TextBox{Text=technicalDetails??"",IsReadOnly=true,
                TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(12)}});

            var top=new StackPanel{Margin=new Thickness(0,0,0,12)};DockPanel.SetDock(top,Dock.Top);content.Children.Add(top);
            var metrics=new UniformGrid{Rows=1};top.Children.Add(metrics);
            decimal? total=(decimal?)quote?["total_rmb"]??estimate?.Total;
            AddQuoteMetric(metrics,project?(trial?"试排含税估算":"含税估算"):"比较费用",total,"元",true);
            if(project)
            {
                AddQuoteMetric(metrics,"税前合计",(decimal?)quote?["before_tax_rmb"],"元");
                AddQuoteMetric(metrics,"税金",(decimal?)quote?["tax_rmb"],"元");
                AddQuoteMetric(metrics,"含税单方",(decimal?)quote?["after_tax_rmb_per_m2"],"元/m²");
                var area=(decimal?)quote?["accounting_area_m2"];
                if(area.HasValue)top.Children.Add(new TextBlock{Text=$"计价面积 {area.Value:0.00####} m²"+
                    ((string)quote["accounting_area_source"] is string areaSource&&!string.IsNullOrWhiteSpace(areaSource)?"（"+areaSource+"）":""),
                    Margin=new Thickness(0,8,0,0),Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap});
            }
            if(trial)
                top.Children.Add(new TextBlock{Text=pricingStatus,Foreground=Brushes.SaddleBrown,
                    Margin=new Thickness(0,8,0,0),TextWrapping=TextWrapping.Wrap});
            var pending=rows.Where(row=>row.IsPending).ToList();
            if(pending.Count>0)
                top.Children.Add(new TextBlock{Text=$"{string.Join("、",pending.Select(row=>row.Label))}等 {pending.Count} 项金额待核。图示汇总已计价项目。",
                    Foreground=Brushes.SaddleBrown,Margin=new Thickness(0,6,0,0),TextWrapping=TextWrapping.Wrap});

            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2.2,GridUnitType.Star),MinWidth=572});
            body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=250});content.Children.Add(body);
            var tablePanel=new Grid{Margin=new Thickness(0,0,12,0)};body.Children.Add(tablePanel);
            var tableSpace=new RowDefinition();
            tablePanel.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            tablePanel.RowDefinitions.Add(tableSpace);
            tablePanel.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var tableHeader=new WrapPanel{Margin=new Thickness(0,0,0,6)};tablePanel.Children.Add(tableHeader);
            tableHeader.Children.Add(new TextBlock{Text="计价明细",FontSize=17,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)});
            const string all="全部费用";
            var sections=ProjectQuoteSections.Concat(rows.Select(row=>row.Section)).Where(s=>s!=null&&rows.Any(row=>row.Section==s)).Distinct().ToList();
            var filter=new ComboBox{ItemsSource=new[]{all}.Concat(sections).ToList(),SelectedIndex=0,MinWidth=142,Visibility=project?Visibility.Visible:Visibility.Collapsed};
            tableHeader.Children.Add(filter);
            var count=new TextBlock{Foreground=Brushes.SlateGray,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)};tableHeader.Children.Add(count);

            var lineDetails=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8),Foreground=Brushes.DarkSlateGray};
            var detailsBorder=new Border{Child= new ScrollViewer{Content=lineDetails,MaxHeight=156,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},
                Background=Brushes.AliceBlue,CornerRadius=new CornerRadius(5),Margin=new Thickness(0,8,0,0)};
            Grid.SetRow(detailsBorder,2);tablePanel.Children.Add(detailsBorder);

            var table=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserSortColumns=true,SelectionMode=DataGridSelectionMode.Single,
                HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,AlternatingRowBackground=Brushes.WhiteSmoke,
                MinRowHeight=34,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            var headerStyle=new Style(typeof(DataGridColumnHeader),(Style)window.FindResource(typeof(DataGridColumnHeader)));
            headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Center));
            var headerText=new FrameworkElementFactory(typeof(TextBlock));
            headerText.SetBinding(TextBlock.TextProperty,new Binding());
            headerText.SetValue(TextBlock.TextAlignmentProperty,TextAlignment.Center);
            headerText.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
            headerStyle.Setters.Add(new Setter(ContentControl.ContentTemplateProperty,new DataTemplate{VisualTree=headerText}));
            table.ColumnHeaderStyle=headerStyle;
            if(project)AddQuoteColumn(table,"项号",nameof(QuoteLine.Number),52);
            var nameStyle=new Style(typeof(TextBlock));
            nameStyle.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(6,0,6,0)));
            nameStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center));
            nameStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty,TextAlignment.Center));
            table.Columns.Add(new DataGridTextColumn{Header="费用项目",Binding=new Binding(nameof(QuoteLine.Label)),ElementStyle=nameStyle,MinWidth=118,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
            AddQuoteColumn(table,"计价工程量",nameof(QuoteLine.Quantity),96,"#,0.######");
            AddQuoteColumn(table,"计量单位",nameof(QuoteLine.QuantityUnit),82,sortBy:nameof(QuoteLine.Unit));
            AddQuoteColumn(table,"计价单价或费率",nameof(QuoteLine.RateText),132,sortBy:nameof(QuoteLine.UnitPrice));
            AddQuoteColumn(table,"金额（元）",nameof(QuoteLine.Amount),101,"N2",amount:true);
            if(project)AddQuoteColumn(table,"折合 元/m²",nameof(QuoteLine.AmountPerM2),100,"N2");
            Grid.SetRow(table,1);tablePanel.Children.Add(table);

            var chartPanel=new DockPanel();
            var chartBorder=new Border{Child=chartPanel,Background=Brushes.WhiteSmoke,BorderBrush=Brushes.Gainsboro,
                BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(7),Padding=new Thickness(12)};
            Grid.SetColumn(chartBorder,1);body.Children.Add(chartBorder);
            var chartHeader=new StackPanel{Margin=new Thickness(0,0,0,7)};DockPanel.SetDock(chartHeader,Dock.Top);chartPanel.Children.Add(chartHeader);
            chartHeader.Children.Add(new TextBlock{Text=project?"含税费用构成":"已计价项目",FontSize=17,FontWeight=FontWeights.SemiBold});
            if(project&&rows.Count>0)chartHeader.Children.Add(new TextBlock{Text="点击费用类别查看计价明细。",
                Foreground=Brushes.SlateGray,Margin=new Thickness(0,3,0,0),TextWrapping=TextWrapping.Wrap});
            if(project&&rows.Count>0)
            {
                var note=new TextBlock{Text="模具费为扣除回收抵减后的净额。",Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,9,0,0)};
                DockPanel.SetDock(note,Dock.Bottom);chartPanel.Children.Add(note);
            }
            var bars=new StackPanel();Grid.SetIsSharedSizeScope(bars,true);
            chartPanel.Children.Add(new ScrollViewer{Content=bars,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            var values=rows.Where(row=>row.Amount.HasValue).GroupBy(row=>project?row.Section:row.Label)
                .Select(g=>new {Name=g.Key,Amount=g.Sum(row=>row.Amount.Value)}).OrderByDescending(x=>x.Amount).ToList();
            decimal denominator=project&&total.HasValue?total.Value:values.Sum(x=>x.Amount);
            if(values.Count==0)bars.Children.Add(new TextBlock{Text="暂无已计价项目"});
            else
            {
                var headings=QuoteBarColumns("费用类别","金额（元）","占比",true);
                headings.Margin=new Thickness(project?9:0,0,project?9:0,5);
                bars.Children.Add(headings);
            }
            foreach(var value in values)
                AddQuoteBar(bars,value.Name,value.Amount,denominator,project?(Action)(()=>filter.SelectedItem=value.Name):null);

            void ShowSelectedLine()
            {
                if(!(table.SelectedItem is QuoteLine row)) {lineDetails.Text="选择一条费用查看算式和取量依据。";return;}
                var details=new List<string>{string.IsNullOrWhiteSpace(row.Number)?row.Label:row.Number+"  "+row.Label,
                    "本方案算式  "+row.Equation};
                if(!string.IsNullOrWhiteSpace(row.Basis))details.Add("取量与口径  "+row.Basis);
                lineDetails.Text=string.Join(Environment.NewLine,details);
            }
            void ShowRows()
            {
                string section=(string)filter.SelectedItem;
                var shown=section==null||section==all?rows:rows.Where(row=>row.Section==section).ToList();
                tableSpace.Height=shown.Count<=4?GridLength.Auto:new GridLength(1,GridUnitType.Star);
                table.ItemsSource=shown;count.Text=$"{shown.Count} 项";
                table.SelectedIndex=shown.Count==0?-1:0;
                if(shown.Count>0)table.ScrollIntoView(table.SelectedItem);
                ShowSelectedLine();
            }
            table.SelectionChanged+=(s,e)=>ShowSelectedLine();filter.SelectionChanged+=(s,e)=>ShowRows();ShowRows();
            tabs.SelectedIndex=0;return window;
        }

        private static void AddQuoteMetric(Panel panel,string label,decimal? value,string unit,bool primary=false)
        {
            var stack=new StackPanel();
            stack.Children.Add(new TextBlock{Text=label,Foreground=Brushes.SlateGray});
            stack.Children.Add(new TextBlock{Text=value.HasValue?$"{value.Value:N2} {unit}":"待核",FontSize=primary?23:19,
                Foreground=primary?Brushes.MidnightBlue:Brushes.DarkSlateGray,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,4,0,0)});
            panel.Children.Add(new Border{Child=stack,Background=primary?Brushes.AliceBlue:Brushes.WhiteSmoke,CornerRadius=new CornerRadius(6),
                Padding=new Thickness(12,8,8,8),Margin=new Thickness(0,0,8,0)});
        }

        private static void AddQuoteColumn(DataGrid table,string label,string field,double width,string format=null,string sortBy=null,bool amount=false)
        {
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(6,0,6,0)));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty,TextAlignment.Center));
            if(amount)
            {
                style.Triggers.Add(new DataTrigger{Binding=new Binding(nameof(QuoteLine.IsPending)),Value=true,Setters={new Setter(TextBlock.ForegroundProperty,Brushes.SaddleBrown)}});
                style.Triggers.Add(new DataTrigger{Binding=new Binding(nameof(QuoteLine.IsCredit)),Value=true,Setters={new Setter(TextBlock.ForegroundProperty,Brushes.SeaGreen)}});
            }
            table.Columns.Add(new DataGridTextColumn{Header=label,Width=width,ElementStyle=style,SortMemberPath=sortBy??field,
                Binding=new Binding(field){StringFormat=format,TargetNullValue=amount?"待核":"—"}});
        }

        private static Grid QuoteBarColumns(string name,string amount,string share,bool heading=false)
        {
            var columns=new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            columns.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto,SharedSizeGroup="QuoteAmount"});
            columns.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto,SharedSizeGroup="QuoteShare"});
            columns.Children.Add(new TextBlock{Text=name,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=name});
            var amountText=new TextBlock{Text=amount,TextAlignment=TextAlignment.Right,Margin=new Thickness(8,0,0,0),
                FontWeight=heading?FontWeights.Normal:FontWeights.SemiBold};
            var shareText=new TextBlock{Text=share,TextAlignment=TextAlignment.Right,Margin=new Thickness(12,0,0,0)};
            if(heading)foreach(var text in new[]{(TextBlock)columns.Children[0],amountText,shareText})text.Foreground=Brushes.SlateGray;
            Grid.SetColumn(amountText,1);columns.Children.Add(amountText);
            Grid.SetColumn(shareText,2);columns.Children.Add(shareText);
            return columns;
        }

        private static void AddQuoteBar(Panel parent,string name,decimal amount,decimal denominator,Action filter)
        {
            var row=new StackPanel();
            decimal? share=denominator>0?amount/denominator:(decimal?)null;
            row.Children.Add(QuoteBarColumns(name,amount.ToString("N2"),share?.ToString("0.00%")??"—"));
            var strip=new Grid{Height=7,Background=Brushes.Gainsboro,Margin=new Thickness(0,5,0,0)};row.Children.Add(strip);
            double fill=(double)Math.Min(1,Math.Abs(share.GetValueOrDefault()));
            strip.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(fill,GridUnitType.Star)});
            strip.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-fill,GridUnitType.Star)});
            strip.Children.Add(new Border{Background=amount<0?Brushes.SeaGreen:new SolidColorBrush(Color.FromRgb(68,106,183)),CornerRadius=new CornerRadius(3)});
            if(filter==null){row.Margin=new Thickness(0,4,0,8);parent.Children.Add(row);return;}
            var button=new Button{Content=row,Padding=new Thickness(8,5,8,6),Margin=new Thickness(0,0,0,4),HorizontalContentAlignment=HorizontalAlignment.Stretch,
                ToolTip="查看"+name+"明细"};
            button.SetResourceReference(FrameworkElement.StyleProperty,"EconomicsQuoteBar");
            button.Click+=(s,e)=>filter();parent.Children.Add(button);
        }
    }
}
