using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Axisnetextr
{
    public sealed partial class ArchitecturalDrawingWizard
    {
        private ScrollViewer reviewScroll;
        private bool checkingItem;
        private StackPanel drawingGuide;
        private TextBlock drawingTitle,drawingHint,drawingCount;
        private Button backPoint;
        private readonly Dictionary<string,int> attentionByFloor=new Dictionary<string,int>();
        private static readonly Brush ReviewInk=new SolidColorBrush(Color.FromRgb(27,59,85));
        private static readonly Brush ReviewMuted=new SolidColorBrush(Color.FromRgb(76,98,118));
        private static readonly Brush ReviewWarning=new SolidColorBrush(Color.FromRgb(146,67,16));
        private static readonly Brush ReviewOk=new SolidColorBrush(Color.FromRgb(0,104,90));

        private static TextBlock ReviewText(string text,Brush color,double size=13,bool bold=false) =>
            new TextBlock { Text=text,Foreground=color,FontSize=size,
                FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center };

        private static string FloorLabel(DrawingSource floor) =>
            int.TryParse(floor.FloorName,out _)?floor.FloorName+" 层":floor.FloorName;

        private void ReviewHeading(string title,string info,Brush color=null)
        {
            var row=new DockPanel {Margin=new Thickness(0,9,0,6)};
            var state=ReviewText(info,color??ReviewMuted,13,true);
            DockPanel.SetDock(state,Dock.Right);
            state.Margin=new Thickness(10,0,0,0);
            row.Children.Add(state);
            row.Children.Add(ReviewText(title,ReviewInk,15,true));
            right.Children.Add(row);
        }

        private void ReviewDivider() =>
            right.Children.Add(new Border { Height=1,Margin=new Thickness(0,12,0,2),
                Background=new SolidColorBrush(Color.FromRgb(217,226,235)) });

        private UniformGrid ReviewRow(int columns)
        {
            var row=new UniformGrid { Columns=columns, Margin=new Thickness(-3,0,-3,0) };
            right.Children.Add(row);
            return row;
        }

        private Button ReviewButton(Panel host,string text,Action action,string icon=null)
        {
            var button=ActionButton(host,text,action,icon);
            button.Padding=new Thickness(4,5,4,5);
            button.Margin=host is UniformGrid?new Thickness(3):new Thickness(0,3,0,3);
            return button;
        }

        private Button ReviewMenu(Panel host,string name,params (string title,Action action)[] entries)
        {
            var menu=new ContextMenu { Placement=PlacementMode.Bottom, MinWidth=192, FontSize=14 };
            foreach(var entry in entries)
            {
                if(entry.action==null){menu.Items.Add(new Separator());continue;}
                var item=new MenuItem {Header=entry.title,Padding=new Thickness(6,7,12,7)};
                var action=entry.action;
                item.Click+=(s,e)=>Run(action);
                menu.Items.Add(item);
            }
            var button=ReviewButton(host,name+" ▾",()=>menu.IsOpen=true);
            menu.PlacementTarget=button;
            button.ContextMenu=menu;
            return button;
        }

        private void AddDrawingCommands()
        {
            var tools=ReviewRow(3);
            ReviewMenu(tools,"补画",("墙体",()=>BeginAdd("墙体")),("门窗洞口",()=>BeginAdd("门窗洞口")),
                ("楼板洞口",()=>BeginAdd("楼板洞口")),("空间",()=>BeginAdd("空间")),("楼梯",()=>BeginAdd("楼梯")),
                ("屋面区域",()=>BeginAdd("屋面区域")),("平台区域",()=>BeginAdd("平台区域")),("辅助区域",()=>BeginAdd("辅助区域")));
            ReviewMenu(tools,"修复",("补齐本层墙体交接",RepairFloorJunctions),
                ("补查本层门窗洞口",RecoverFloorOpenings),("按门窗编号统一尺寸",OpeningDimensions));
            ReviewMenu(tools,"楼层",("添加下一楼层",AddNextFloor),("记录本层特殊条件",CompleteInventory),
                (null,null),("重新框选本层",()=>ShowStep(1)),("重新识别并替换本层",RecognizeAgain));
        }

        private void AddNextFloor()
        {
            active=null;scope=null;basePoint=null;
            RefreshFloors();ShowStep(1);Fit(false);
        }

        private void RecognizeAgain()
        {
            if(active==null)return;
            ShowStep(1);
            Recognize();
        }

        private void RecoverFloorOpenings()
        {
            if(active==null)return;
            StoreEditor();
            int count=ArchitecturalTopology.RecoverOpenings(active,project.Items,project.Drawings.FirstOrDefault(d=>Same(d.Path,active.Path)));
            if(count>0){active.InventoryReviewed=false;Invalidate();}
            SelectItem(null);Fit(true);
            status.Text=count>0?"已更新 "+count+" 处洞口，请核对尺寸和所属墙。":"没有发现需要补画的洞口。";
        }

        private static string ItemTitle(ArchitecturalItem x) =>
            string.IsNullOrWhiteSpace(x.Label)?x.Kind:x.Label;

        private string IssueDescription(ArchitecturalItem item)
        {
            if(item.Kind=="待核墙线")return "对照底图判断这段线是墙体还是辅助线。";
            if(item.Kind=="门窗洞口")
            {
                var problem=ArchitecturalTopology.OpeningHostIssue(item,project.Items);
                if(!string.IsNullOrEmpty(problem))return Friendly(problem);
            }
            return string.IsNullOrWhiteSpace(item.RecognitionIssue)?"对照底图核对位置和尺寸。":Friendly(item.RecognitionIssue);
        }

        // Openings deliberately mask host wall strokes. Draw the pending and
        // selected traces after that pass so a short wall stays visible.
        private void DrawReviewMarks()
        {
            if(!active.BaseX.HasValue || !active.BaseY.HasValue)return;
            foreach(var item in project.Items.Where(x=>x.SourceId==active.Id && x!=selected && !x.Excluded &&
                         ArchitecturalTopology.NeedsAttention(x) && !ArchitecturalWorkflow.ExcludedWithWall(project,x)))
                DrawReviewMark(item,false);
            if(selected!=null && selected.SourceId==active.Id)DrawReviewMark(selected,true);
        }

        private void DrawReviewMark(ArchitecturalItem item,bool chosen)
        {
            List<Point> points;
            try {points=GlobalPoints(item);}
            catch(Exception e) when(e is InvalidOperationException || e is FormatException || e is ArgumentException) {return;}
            if(points.Count<2)return;
            var a=Screen(points[0]);
            var b=Screen(points[1]);
            var color=chosen?Brushes.Crimson:Brushes.DarkOrange;
            Poly(points,Brushes.White,chosen?6:4);
            Poly(points,color,chosen?3.5:2);
            if(points.Count!=2)return;
            if(!chosen && (b-a).Length>=18)return;
            var ends=(b-a).Length<10?new[]{a+(b-a)*.5}:new[]{a,b};
            foreach(var p in ends)
            {
                double radius=chosen?5:4.5;
                var dot=new System.Windows.Shapes.Ellipse {Width=2*radius,Height=2*radius,Tag=item,
                    Stroke=color,StrokeThickness=2.5,Fill=Brushes.White,IsHitTestVisible=false};
                Canvas.SetLeft(dot,p.X-radius);Canvas.SetTop(dot,p.Y-radius);canvas.Children.Add(dot);
            }
        }

        private void FocusReviewItem(ArchitecturalItem item)
        {
            SelectItem(item);
            FocusItem(item);
            status.Text=FloorLabel(active)+" · "+ItemTitle(item)+"    "+IssueDescription(item);
        }

        private void BuildReviewTools()
        {
            checkingItem=false;
            right.Children.Clear();
            reviewScroll?.ScrollToHome();
            if(active==null){Note("请先在左侧选择楼层。");return;}
            var visible=project.Items.Where(x=>x.SourceId==active.Id && !x.Excluded &&
                !ArchitecturalWorkflow.ExcludedWithWall(project,x)).ToList();
            var pending=visible.Where(x=>ArchitecturalTopology.NeedsAttention(x,project.Items)).ToList();
            attentionByFloor[active.Id]=pending.Count;
            int boards=visible.Count(x=>x.Kind=="楼板区域");
            ReviewHeading(FloorLabel(active)+" · 识别结果", pending.Count==0?"无识别疑点":pending.Count+" 处待核",
                pending.Count==0?ReviewOk:ReviewWarning);
            right.Children.Add(ReviewText("墙体 "+visible.Count(x=>x.Kind=="墙体")+" 面    门窗 "+visible.Count(x=>x.Kind=="门窗洞口")+" 处",ReviewMuted));
            if(pending.Count!=0)
            {
                var queue=new StackPanel();
                var block=new Border {Background=new SolidColorBrush(Color.FromRgb(255,248,236)),
                    Margin=new Thickness(0,8,0,0),CornerRadius=new CornerRadius(4),Padding=new Thickness(9,6,9,6),Child=queue};
                right.Children.Add(block);
                var reason=ReviewText(pending.Count==1?IssueDescription(pending[0]):"点选下方对象，在底图上逐项核对。",ReviewWarning);
                reason.Margin=new Thickness(0,0,0,4);
                queue.Children.Add(reason);
                var items=new StackPanel();
                queue.Children.Add(new ScrollViewer { Content=items,MaxHeight=132,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled });
                foreach(var item in pending)
                {
                    var where=ReviewButton(items,"定位 "+ItemTitle(item),()=>FocusReviewItem(item),"locate");
                    where.HorizontalContentAlignment=HorizontalAlignment.Left;
                    where.ToolTip=ItemTitle(item)+"\n"+IssueDescription(item);
                    where.Content=new TextBlock{Text="定位  "+ItemTitle(item),TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=164};
                }
            }
            ReviewDivider();
            ReviewHeading("楼板区域",boards==0?"尚未画板区":"已绘 "+boards+" 块");
            ReviewButton(right,"拾取闭合板区",BeginRegion,"layout").ToolTip="点选墙线围合的区域，核对边界后完成绘制。";
            var areas=ReviewRow(2);
            ReviewButton(areas,"画矩形",BeginRectangle,"draw").ToolTip="在图上点选两个对角点。";
            ReviewButton(areas,"画多边形",()=>BeginAdd("楼板区域"),"draw").ToolTip="沿板区边界逐点绘制。";
            ReviewDivider();
            ReviewHeading("楼层标高",active.Bottom.HasValue&&active.Top.HasValue?"已填写":"未填写");
            if(active.Bottom.HasValue || active.Top.HasValue)
                right.Children.Add(ReviewText("底 "+(N(active.Bottom)==""?"—":N(active.Bottom))+"    顶 "+
                    (N(active.Top)==""?"—":N(active.Top))+" mm",ReviewMuted));
            ReviewButton(right,"核对各层标高",PickFloorLevels,"review");
            ReviewDivider();
            ReviewHeading("编辑工具","");
            AddDrawingCommands();
        }

        private void BuildObjectHeading(ArchitecturalItem item)
        {
            reviewScroll?.ScrollToHome();
            checkingItem=ArchitecturalTopology.NeedsAttention(item,project.Items);
            var row=ReviewRow(2);
            ReviewButton(row,"本层概况",()=>SelectItem(null),"back");
            ReviewButton(row,"定位对象",()=>FocusItem(item),"locate");
            ReviewHeading(ItemTitle(item),checkingItem?"待核对":FloorLabel(active),checkingItem?ReviewWarning:ReviewMuted);
            if(checkingItem)
            {
                right.Children.Add(ReviewText(IssueDescription(item),ReviewWarning));
                if(item.Kind=="待核墙线" && item.RecognitionIssue!=null)
                    right.Children[right.Children.Count-1].SetValue(FrameworkElement.ToolTipProperty,item.RecognitionIssue);
                if(item.Kind=="待核墙线")
                {
                    var exclude=ReviewButton(right,"排除这段辅助线",()=> {
                        excluded.IsChecked=true;
                        ConfirmSelected();
                    });
                    exclude.ToolTip="从识别结果中排除这段线，保留原始 DWG。";
                }
            }
        }

        private void CancelDrawing()
        {
            mode="inspect";onePickSource=null;dragStart=null;parentTarget=null;
            polygon.Clear();canvas.ReleaseMouseCapture();
            status.Text="已取消当前图上操作。";
            Draw();
        }

        private bool UpdateDrawingGuide()
        {
            bool region=mode=="region" || mode=="regionPreview";
            bool line=mode=="line" || mode=="editline";
            bool area=mode=="polygon" || mode=="editpolygon";
            bool picking=step==2 && (region || line || area || mode=="rectangle" || mode=="parent");
            if(!picking)
            {
                if(reviewScroll.Content!=right){reviewScroll.Content=right;reviewScroll.ScrollToHome();}
                primary.Visibility=Visibility.Visible;
                primary.IsEnabled=true;
                return false;
            }
            if(drawingGuide==null)
            {
                drawingGuide=new StackPanel {Margin=new Thickness(13,16,13,12)};
                drawingTitle=ReviewText("",ReviewInk,16,true);
                drawingCount=ReviewText("",ReviewMuted,13);
                drawingHint=ReviewText("",ReviewInk,14);
                drawingCount.Margin=new Thickness(0,6,0,10);
                drawingHint.Margin=new Thickness(0,0,0,12);
                drawingGuide.Children.Add(drawingTitle);
                drawingGuide.Children.Add(drawingCount);
                drawingGuide.Children.Add(drawingHint);
                backPoint=ReviewButton(drawingGuide,"撤回上一点",()=>{
                    if(polygon.Count>0)polygon.RemoveAt(polygon.Count-1);
                    status.Text="已撤回上一点。";
                },"undo");
                ReviewButton(drawingGuide,"取消绘制",CancelDrawing,"back");
            }
            if(reviewScroll.Content!=drawingGuide){reviewScroll.Content=drawingGuide;reviewScroll.ScrollToHome();}
            int n=polygon.Count;
            bool ready=mode=="regionPreview" || (area && n>=3);
            drawingTitle.Text=region?"拾取闭合板区":mode=="rectangle"?"画矩形板区":mode=="parent"?"指定所属墙":
                (mode.StartsWith("edit")?"重画":"补画")+drawKind;
            drawingCount.Text=(active==null?"":FloorLabel(active))+
                (region||mode=="parent"?"":line||mode=="rectangle"?"    已取 "+n+" / 2 点":"    已取 "+n+" 个顶点");
            drawingHint.Text=mode=="region"?"在墙线围合的区域内点一下，查看板区轮廓。":
                mode=="regionPreview"?"检查高亮的板区边界。点其他区域可重新选取，确认后点下方“完成当前绘制”。":
                mode=="parent"?"点选洞口所在的墙。墙在洞口处断开时，点选同厚共线的相邻墙段。":
                mode=="rectangle"?(n==0?"在图上点选矩形的第一个角点。":"点选对角点，自动完成矩形板区。"):
                line?(n==0?"在图上点选第一个端点。":"点选第二个端点，自动完成绘制。"):
                ready?"继续点选顶点，或点下方“完成当前绘制”闭合边界。":
                "沿边界依次点选顶点，还需至少 "+(3-n)+" 个点。";
            backPoint.Visibility=(!region && mode!="parent" && n>0)?Visibility.Visible:Visibility.Collapsed;
            primary.Content="完成当前绘制";
            primary.Visibility=ready?Visibility.Visible:Visibility.Collapsed;
            primary.IsEnabled=ready;
            return true;
        }

        private bool PendingHere => active!=null && attentionByFloor.TryGetValue(active.Id,out var n) && n>0;
        private DrawingSource OtherPendingFloor() => project.Sources.FirstOrDefault(f=>f.DrawingRole=="平面" &&
            f.Id!=active?.Id && attentionByFloor.TryGetValue(f.Id,out var n) && n>0);

        private string ReviewAction()
        {
            if(checkingItem && selected!=null)
            {
                if(excluded?.IsChecked==true)return "排除并继续";
                return (string)itemKind?.SelectedItem=="待核墙线"?"保留为墙并继续":"确认并继续";
            }
            if(PendingHere)return "定位待核项";
            var next=OtherPendingFloor();
            return next==null?"进入结构布置":"核对下一层";
        }

        private bool ContinueReview()
        {
            if(checkingItem && selected!=null){ConfirmSelected();return true;}
            if(PendingHere){NextIssue();return true;}
            var next=OtherPendingFloor();
            if(next==null)return false;
            SelectFloor(next);
            NextIssue();
            return true;
        }
    }
}
