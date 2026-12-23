using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Axisnetextr
{
    public sealed partial class ArchitecturalDrawingWizard
    {
        private readonly ComboBox snapSource=new ComboBox{ItemsSource=new[]{"墙边与已画板边","墙中心与已画板边","仅轴网","全部底图","轴网、墙边与板边"},SelectedIndex=3,Width=180,Margin=new Thickness(4),ToolTip="默认捕捉全部底图线的交点和端点，不限制图层名称；需要时可切换到指定来源。"};
        private List<PrecisionPoint> snapCandidates=new List<PrecisionPoint>();
        private int snapChoice;private bool snapExplicit;
        private sealed class PageDraft
        {
            public double Scale,X,Y;public string Mode,Kind,SelectedId;public List<Point> Points;
        }
        private readonly Dictionary<string,PageDraft> pageDrafts=new Dictionary<string,PageDraft>();
        private readonly Dictionary<string,Stack<string>> reviewHistory=new Dictionary<string,Stack<string>>();

        private void RememberReviewItem()
        {
            if(step!=2||active==null||selected==null||selected.SourceId!=active.Id)return;
            if(!reviewHistory.TryGetValue(active.Id,out var visited))
                reviewHistory[active.Id]=visited=new Stack<string>();
            if(visited.Count==0||visited.Peek()!=selected.Id)visited.Push(selected.Id);
        }

        private void PreviousReviewItem()
        {
            if(active==null||!reviewHistory.TryGetValue(active.Id,out var visited))return;
            while(visited.Count>0)
            {
                string id=visited.Pop();
                var item=project.Items.FirstOrDefault(x=>x.Id==id&&x.SourceId==active.Id);
                if(item==null||item==selected)continue;
                SelectReviewItem(item,false);
                FocusItem(item);
                status.Text="已返回上一核对项，可查看或修改。";
                return;
            }
        }

        private string PageKey(int page){return (sheet?.Path??"")+"|"+(active?.Id??"draft")+"|"+page;}
        private void NavigateStep(int target)
        {
            StoreEditor();StoreDraft();
            pageDrafts[PageKey(step)]=new PageDraft{Scale=scale,X=offsetX,Y=offsetY,Mode=mode,Kind=drawKind,SelectedId=selected?.Id,Points=polygon.ToList()};
            ShowStep(target);
            PageDraft saved;
            if(pageDrafts.TryGetValue(PageKey(target),out saved))
            {
                if(target==2&&saved.SelectedId!=null)SelectItem(project.Items.FirstOrDefault(x=>x.Id==saved.SelectedId));
                scale=saved.Scale;offsetX=saved.X;offsetY=saved.Y;mode=saved.Mode;drawKind=saved.Kind;polygon.Clear();polygon.AddRange(saved.Points);
                if(mode=="parent")parentTarget=selected;
            }
            Draw();
        }
        private bool CurrentScopeUnchanged()
        {
            return active!=null&&project.Items.Any(x=>x.SourceId==active.Id)&&Same(sheet?.Path,active.Path)&&
                (floorName?.Text.Trim()??active.FloorName)==active.FloorName&&scope!=null&&active.Scope!=null&&scope.SequenceEqual(active.Scope)&&
                basePoint.HasValue&&basePoint.Value.X==active.BaseX&&basePoint.Value.Y==active.BaseY&&axisLayerOverride==active.AxisLayer&&wallLayerOverride==active.WallLayer;
        }
        private void BeginRectangle()
        {BeginAdd("楼板区域");mode="rectangle";snapChoice=0;snapExplicit=false;canvas.Focus();Draw();status.Text="点选矩形的两个对角点。已画板区保持绿色显示；Tab 切换邻近捕捉点，Backspace 撤回上一点。";}
        private bool HandleDrawingKey(KeyEventArgs e)
        {
            if(!PointMode||Keyboard.FocusedElement is TextBox)return false;
            if(e.Key==Key.Tab&&snapCandidates.Count>0)
            {snapChoice=(snapChoice+((Keyboard.Modifiers&ModifierKeys.Shift)!=0?snapCandidates.Count-1:1))%snapCandidates.Count;snapExplicit=true;hoverSnap=snapCandidates[snapChoice];PaintCapture();e.Handled=true;return true;}
            if(e.Key==Key.Back&&polygon.Count>0){polygon.RemoveAt(polygon.Count-1);Draw();status.Text="已撤回上一顶点；已完成板区不受影响。";e.Handled=true;return true;}
            return false;
        }
        private DrawingSheet ImportReference()
        {
            var pick=new Microsoft.Win32.OpenFileDialog{Filter="建筑参考图纸 (*.dwg)|*.dwg"};if(pick.ShowDialog()!=true)return null;
            if(data==null)throw new InvalidOperationException("离线预览不能读取 DWG，请在 EasyBIM 中选择参考图纸。");
            var reference=DrawingSession.Read(data.Document,pick.FileName).Sheet;
            var old=project.Drawings.FirstOrDefault(x=>Same(x.Path,reference.Path));
            if(old!=null&&old.FileHash!=reference.FileHash)throw new InvalidOperationException("该图纸版本已改变，请另存为新文件后登记，避免覆盖原有来源。");
            if(old==null)project.Drawings.Add(reference);return old??reference;
        }
        private void PickOpeningDimensions(List<ArchitecturalItem> targets)
        {PickOpeningDimensionsFrom(targets,this);}
        private void PickOpeningDimensionsFrom(List<ArchitecturalItem> targets,Window owner,Action refresh=null)
        {
            if(targets.Count==0)return;StoreEditor();SelectItem(targets[0]);FocusItem(targets[0]);
            bool door=targets.All(ArchitecturalTopology.IsDoor);
            double? commonHeight=targets.Select(t=>t.Height).Distinct().Count()==1?targets[0].Height:null;
            double? commonSill=targets.Select(t=>t.Sill).Distinct().Count()==1?targets[0].Sill:null;
            var picker=new DrawingAnnotationWindow(project.Drawings,sheet,"门窗尺寸 · "+targets[0].Label+"（本层 "+targets.Count+" 处）",targets[0].Label,false,door?new[]{"洞高 mm"}:new[]{"洞高 mm","窗台高 mm"},
                door?new[]{commonHeight}:new[]{commonHeight,commonSill},ImportReference,(values,evidence)=>{
                    if(values[0]<=0||(!door&&values[1]<0))throw new InvalidOperationException("洞高须大于零，窗台高度不能为负。");
                    foreach(var target in targets){target.Height=values[0];if(!door)target.Sill=values[1];target.Reviewed=false;target.Evidence+=("\n标注拾取："+evidence);}
                    active.InventoryReviewed=false;Invalidate();selected=null;label=null;SelectItem(targets[0]);Draw();
                });
            foreach(var item in targets){var points=GlobalPoints(item);for(int i=1;i<points.Count;i++)picker.Highlights.Add(new DrawingStroke{X1=points[i-1].X,Y1=points[i-1].Y,X2=points[i].X,Y2=points[i].Y});}
            WorkflowWindows.ShowChild(owner??this,picker,refresh);
        }
        private void PickFloorLevels()
        {
            if(active==null){status.Text="请先建立或选择楼层。";return;}
            var targets=project.Sources.Where(x=>x.DrawingRole=="平面").ToList();
            if(!targets.Any(x=>x.Id==active.Id))targets.Add(active);
            var picker=new ElevationReviewWindow(project.Drawings,sheet,targets.Select(x=>new ElevationFloorEdit{Id=x.Id,Name=x.FloorName,Bottom=x.Bottom,Top=x.Top}),ImportReference,edits=>{
                ElevationRecognition.Validate(edits);
                foreach(var edit in edits){var floor=targets.Single(x=>x.Id==edit.Id);floor.Bottom=edit.Bottom;floor.Top=edit.Top;floor.Evidence+="\n立剖面标高核对："+edit.Evidence;floor.InventoryReviewed=false;
                    foreach(var item in project.Items.Where(x=>x.SourceId==floor.Id))item.SourceRevision=ArchitecturalWorkflow.SourceRevision(floor);
                }
                Invalidate();status.Text="已更新 "+edits.Count+" 个楼层标高；相关结构方案须重新核对。";
            });WorkflowWindows.ShowChild(this,picker);
        }
    }
}
