using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Axisnetextr
{
    internal sealed class DrawingUpdateWindow : Window
    {
        internal bool Replace {get;private set;}
        internal DrawingUpdateWindow(string floors,int count,int details,bool unrecorded)
        {
            Title="更新图纸";
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            Width=536; Height=340; MinWidth=450; MinHeight=258;
            WorkflowUi.Apply(this);
            var root=new DockPanel {Margin=new Thickness(20,16,20,16),Background=Brushes.White};
            Content=root;
            var actions=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
            DockPanel.SetDock(actions,Dock.Bottom); root.Children.Add(actions);
            var info=new StackPanel();
            root.Children.Add(new ScrollViewer {Content=info,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            void Line(string text,double font=14,bool bold=false,Brush ink=null)
            {
                info.Children.Add(new TextBlock {Text=text,TextWrapping=TextWrapping.Wrap,
                    Foreground=ink??new SolidColorBrush(Color.FromRgb(35,59,74)),
                    FontSize=font,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                    LineHeight=font+7,Margin=new Thickness(0,0,0,7)});
            }
            Line("所选楼层已有图纸",20,true);
            Line(floors+"    已记录 "+count+" 个图元    本次 "+details+" 种详图",13);
            if(unrecorded)
                Line("有旧图缺少生成记录。保留原图和现有标注，可另出详图。",14,true,Brushes.SaddleBrown);
            else
            {
                Line("替换原图",15,true);
                Line("更新本插件生成的平面标注和详图。原图元上的手工修改会一并替换。",14,false,Brushes.SaddleBrown);
                WorkflowUi.Command(actions,"替换原图","refresh",()=>{ Replace=true;DialogResult=true; });
            }
            if(details>0)
            {
                Line("另出详图",15,true);
                Line("在旧图右侧放置新版详图。保留原平面及标注，新增楼层正常出图。");
                WorkflowUi.Command(actions,"另出详图","sheet",()=>DialogResult=true,true);
            }
            var close=WorkflowUi.Command(actions,"取消",null,()=>DialogResult=false);
            close.IsCancel=true;
        }
    }

    public static partial class RebarNativeDrawings
    {
        // A second set of labels at the same world coordinates would conceal
        // the existing plan. Only new floor plans and offset details are written.
        internal static List<Sheet> ForUpdate(List<Sheet> sheets,HashSet<string> previous,bool replace)
        {
            return sheets.Where(s=>s.Items.Count>0 && (replace || !s.AtModelCoordinates ||
                !previous.Contains(s.FloorId))).ToList();
        }

        internal static RebarDrawingRun DescribeRun(List<Sheet> sheets)
        {
            var run=new RebarDrawingRun {
                FloorIds=sheets.Select(s=>s.FloorId).Distinct().ToList(),
                PlanFloorIds=sheets.Where(s=>s.AtModelCoordinates).Select(s=>s.FloorId).Distinct().ToList(),
                DetailCodes=new Dictionary<string,string>(),NodeCodes=new Dictionary<string,string>(),
                DetailLocations=new Dictionary<string,string>(),NodeLocations=new Dictionary<string,string>()
            };
            foreach(var sheet in sheets)
            foreach(var page in sheet.Pages)
            foreach(string target in page.TargetIds)
            {
                bool node=page.Title=="节点剖面";
                (node?run.NodeCodes:run.DetailCodes)[target]=page.Code;
                (node?run.NodeLocations:run.DetailLocations)[target]=sheet.FloorId;
            }
            return run;
        }

        // Common details can be stored on another floor. On replacement, a
        // removed detail must not remain "generated" in that floor's index.
        internal static void RetireDrawings(List<RebarDrawingRun> prior,RebarDrawingRun current,
            HashSet<string> floors,HashSet<string> removed)
        {
            foreach(var old in prior)
            {
                bool affected=old.ElementIds?.RemoveAll(id=>removed.Contains(id))>0;
                old.PlanFloorIds?.RemoveAll(floors.Contains);
                if(old.DetailLocations==null)
                {
                    if(!affected)continue;
                    // Legacy runs do not say which floor holds a common detail.
                    old.DetailCodes=null;old.NodeCodes=null;
                    old.PlanFloorIds=(old.PlanFloorIds??old.FloorIds??new List<string>()).Where(f=>!floors.Contains(f)).ToList();
                    continue;
                }
                void Retire(Dictionary<string,string> locations,Dictionary<string,string> codes,
                    Dictionary<string,string> newLocations,Dictionary<string,string> newCodes)
                {
                    if(locations==null||codes==null)return;
                    foreach(var pair in locations.Where(p=>floors.Contains(p.Value)).ToList())
                    {
                        if(codes.TryGetValue(pair.Key,out string code) && current.ModelFingerprint==old.ModelFingerprint &&
                            current.DraftFingerprint==old.DraftFingerprint)
                        {
                            var same=newCodes.FirstOrDefault(p=>p.Value==code);
                            if(same.Key!=null)
                            {
                                // Keep the cross-floor link if this exact type was redrawn.
                                newLocations[pair.Key]=newLocations[same.Key]; newCodes[pair.Key]=same.Value;
                            }
                        }
                        locations.Remove(pair.Key);codes.Remove(pair.Key);
                    }
                }
                Retire(old.DetailLocations,old.DetailCodes,current.DetailLocations,current.DetailCodes);
                Retire(old.NodeLocations,old.NodeCodes,current.NodeLocations,current.NodeCodes);
            }
        }
    }
}
