using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Newtonsoft.Json;
namespace Axisnetextr
{
    public sealed partial class ArchitecturalDrawingWizard
    {
        private readonly System.Windows.Threading.DispatcherTimer recoveryTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        private bool recoveryPending;
        private void ScheduleRecovery(){recoveryPending=true;recoveryTimer.Stop();recoveryTimer.Start();}
        private void FlushRecovery()
        {
            recoveryTimer.Stop();if(!recoveryPending)return;
            try{project.WizardSession=InteractionState();WorkflowProjectFiles.SaveRecovery(project);recoveryPending=false;}
            catch(Exception ex){status.Text="自动备份未写入："+ex.Message+"。请使用保存项目。";}
        }
        private void RestoreRecovery()
        {
            recoveryTimer.Stop();var expected=WorkflowProjectFiles.RecoveryPath(project);var d=new Microsoft.Win32.OpenFileDialog{Filter="自动备份 (*.autosave.json)|*.autosave.json|项目记录 (*.json)|*.json",FileName=WorkflowProjectFiles.RecoveryPath(project)};
            if(d.ShowDialog()!=true){if(recoveryPending)recoveryTimer.Start();return;}
            var original=Same(d.FileName,expected)?projectPath:null;LoadPath(d.FileName);recoveryPending=false;projectPath=original;WorkflowProjectFiles.Remember(project,original);status.Text="已恢复所选备份；检查后保存项目。";
        }
        private readonly Stack<string> undoArchitecture=new Stack<string>(),redoArchitecture=new Stack<string>();
        private bool restoringHistory;
        private int coordinateEpoch;
        private sealed class ArchitectureEditState
        {
            public ArchitecturalProject Data {get;set;}
            public DrawingInteractionState View {get;set;}
        }
        private DrawingInteractionState InteractionState(){return new DrawingInteractionState{FloorId=active?.Id,SelectedId=selected?.Id,Path=sheet?.Path,Mode=mode,Kind=drawKind,Step=step,Scale=scale,OffsetX=offsetX,OffsetY=offsetY,Points=polygon.SelectMany(p=>new[]{p.X,p.Y}).ToList()};}
        private string EditState()
        {
            return JsonConvert.SerializeObject(new ArchitectureEditState{Data=new ArchitecturalProject{Sources=project.Sources,Items=project.Items,Choices=project.Choices,WizardDraft=project.WizardDraft,ArchitectureStamp=project.ArchitectureStamp,CandidateInputStamp=project.CandidateInputStamp,ArrangementStamp=project.ArrangementStamp,EngineeringReview=project.EngineeringReview},View=InteractionState()});
        }
        private void RestoreInteraction(DrawingInteractionState v)
        {
            if(v==null||v.Points==null||v.Points.Count%2!=0||v.Points.Any(x=>!StructuralLayoutWorkflow.Finite(x))||!StructuralLayoutWorkflow.Finite(v.Scale)||v.Scale<=0||!StructuralLayoutWorkflow.Finite(v.OffsetX)||!StructuralLayoutWorkflow.Finite(v.OffsetY))return;
            var d=project.Drawings.FirstOrDefault(x=>Same(x.Path,v.Path));if(d==null)return;sheet=d;active=project.Sources.FirstOrDefault(x=>x.Id==v.FloorId&&Same(x.Path,d.Path));selected=null;label=null;
            if(active!=null){axisLayerOverride=active.AxisLayer;wallLayerOverride=active.WallLayer;scope=active.Scope;basePoint=active.BaseX.HasValue&&active.BaseY.HasValue?(Point?)new Point(active.BaseX.Value,active.BaseY.Value):null;}
            else{scope=new double[0];basePoint=null;axisLayerOverride=wallLayerOverride=null;}
            ShowStep(Math.Max(0,Math.Min(2,v.Step)));if(v.SelectedId!=null)SelectItem(project.Items.FirstOrDefault(x=>x.Id==v.SelectedId));scale=v.Scale;offsetX=v.OffsetX;offsetY=v.OffsetY;mode=v.Mode??"inspect";drawKind=v.Kind;polygon.Clear();for(int i=0;i<v.Points.Count;i+=2)polygon.Add(new Point(v.Points[i],v.Points[i+1]));
            if(mode=="parent")parentTarget=selected;
            Draw();
        }
        private void RestoreEditState(string json)
        {
            var state=JsonConvert.DeserializeObject<ArchitectureEditState>(json);var p=state.Data;
            project.Sources=p.Sources;project.Items=p.Items;project.Choices=p.Choices;project.WizardDraft=p.WizardDraft;project.ArchitectureStamp=p.ArchitectureStamp;project.CandidateInputStamp=p.CandidateInputStamp;project.ArrangementStamp=p.ArrangementStamp;project.EngineeringReview=p.EngineeringReview;
            pageDrafts.Clear();selected=null;label=null;foreach(var s in project.Structure.Schemes)s.ConfirmedStamp=null;RefreshFloors();RestoreInteraction(state.View);
        }
        private void UndoArchitecture(bool redo)
        {
            if(!redo)TrackArchitecture(()=>{StoreEditor();StoreDraft();});
            var from=redo?redoArchitecture:undoArchitecture;var to=redo?undoArchitecture:redoArchitecture;if(from.Count==0){status.Text=redo?"没有可重做的编辑。":"没有可撤销的编辑。";return;}
            restoringHistory=true;try{to.Push(EditState());RestoreEditState(from.Pop());ScheduleRecovery();status.Text=redo?"已重做建筑编辑；结构方案需重新核对。":"已撤销建筑编辑；原始 DWG 未修改。";}finally{restoringHistory=false;}
        }
        private void TrackArchitecture(Action action)
        {
            if(restoringHistory){action();return;}var oldProject=project;int oldEpoch=coordinateEpoch;string before=EditState();try{action();}catch{if(oldProject==project){restoringHistory=true;try{RestoreEditState(before);}finally{restoringHistory=false;}}throw;}
            if(oldProject!=project||coordinateEpoch!=oldEpoch){undoArchitecture.Clear();redoArchitecture.Clear();return;}
            string after=EditState();
            // Navigation preserves the page draft and does not consume undo history.
            var a=JsonConvert.DeserializeObject<ArchitectureEditState>(before);var b=JsonConvert.DeserializeObject<ArchitectureEditState>(after);
            bool sameView=a.View.Step==b.View.Step&&a.View.FloorId==b.View.FloorId&&a.View.SelectedId==b.View.SelectedId&&Same(a.View.Path,b.View.Path);
            bool changed=JsonConvert.SerializeObject(a.Data)!=JsonConvert.SerializeObject(b.Data)||(sameView&&!a.View.Points.SequenceEqual(b.View.Points));
            if(changed){undoArchitecture.Push(before);redoArchitecture.Clear();if(undoArchitecture.Count>30){var kept=undoArchitecture.Take(30).Reverse().ToList();undoArchitecture.Clear();foreach(var value in kept)undoArchitecture.Push(value);}}
            project.WizardSession=InteractionState();if(changed)ScheduleRecovery();
        }
    }
}
