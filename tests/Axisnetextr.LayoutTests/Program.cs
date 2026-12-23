using System;
using System.Collections.Generic;
using System.Linq;
using Axisnetextr;
class Program {
 static int n;
 static void Check(bool x,string label) { if(!x) throw new Exception(label); n++; }
 static LayoutInputElement Wall(string id) { return new LayoutInputElement { Id=id,FloorId="f1",Kind="wall",Geometry=new[]{0.0,0,0,4000,0,3000,200},Content="source" }; }
 static void Ready(LayoutReviewPackage p) { foreach(var d in p.Decisions)d.Reviewed=true;p.SupportReviewCompleted=true;p.SupportReviewNote="测试支承记录"; }
 static void Main(){
 var input=new List<LayoutInputElement>{Wall("w1"),Wall("w2")};
 var p=StructuralLayoutWorkflow.Create(input);
 string reason;
 Check(!StructuralLayoutWorkflow.CanSlice(p,input,out reason),"draft blocks");
 Ready(p);Check(StructuralLayoutWorkflow.Confirm(p,input).Count==0,"confirm");
 Check(StructuralLayoutWorkflow.CanSlice(p,input,out reason),"approved passes");
 Check(StructuralLayoutWorkflow.InputFingerprint(input)==StructuralLayoutWorkflow.InputFingerprint(input.AsEnumerable().Reverse()),"order stable");
 var changed=new List<LayoutInputElement>{Wall("w1"),Wall("w2")};changed[0].Geometry[3]+=.00001;
 Check(!StructuralLayoutWorkflow.CanSlice(p,changed,out reason),"tiny geometry change invalidates");
 changed[0]=Wall("w1");changed[0].Content="hole changed";
 Check(!StructuralLayoutWorkflow.CanSlice(p,changed,out reason),"source content invalidates");
 p.Decisions[0].Include=false;p.Decisions[0].Note="隔墙";
 Check(!StructuralLayoutWorkflow.CanSlice(p,input,out reason),"decision edit invalidates");
 Check(StructuralLayoutWorkflow.Confirm(p,input).Count==0,"reconfirm");
 Check(!StructuralLayoutWorkflow.SelectedIds(p).Contains("w1"),"excluded filtered");
 input.Add(new LayoutInputElement{Id="canopy",FloorId="f1",Kind="auxiliary",Geometry=new[]{1.0},Content=""});
 p=StructuralLayoutWorkflow.Create(input);Ready(p);p.Decisions.Last().Include=true;
 Check(StructuralLayoutWorkflow.Confirm(p,input).Count>0,"auxiliary never included");
 p.Decisions.Last().Include=false;p.Decisions.Last().Note="轻钢雨棚排除";
 Check(StructuralLayoutWorkflow.Confirm(p,input).Count==0,"auxiliary excluded");
 p.Inputs[0].Geometry[0]=double.NaN;
 Check(StructuralLayoutWorkflow.Confirm(p,input).Count>0,"nonfinite blocked");
 input=new List<LayoutInputElement>{Wall("w1"),Wall("w1")};p=StructuralLayoutWorkflow.Create(input);Ready(p);
 Check(StructuralLayoutWorkflow.Confirm(p,input).Count>0,"duplicate blocked");
 input=new List<LayoutInputElement>{Wall("w1")};p=StructuralLayoutWorkflow.Create(input);Ready(p);p.Decisions.Clear();
 Check(StructuralLayoutWorkflow.Confirm(p,input).Count>0,"missing decision blocked");
 input=new List<LayoutInputElement>{Wall("w1"),new LayoutInputElement{Id="h1",FloorId="f1",Kind="opening",Geometry=new[]{0.0,0,0,900,0,0},Content="height=2100"}};
 p=StructuralLayoutWorkflow.Create(input);Ready(p);p.Decisions[1].Include=false;p.Decisions[1].Note="不能忽略洞口";
 Check(StructuralLayoutWorkflow.Confirm(p,input).Count>0,"opening cannot be ignored");
 p.Decisions[1].Include=true;Check(StructuralLayoutWorkflow.Confirm(p,input).Count==0,"opening included");
 p.SupportReviewNote="changed";
 Check(!StructuralLayoutWorkflow.CanSlice(p,input,out reason),"support decision edit invalidates");
 Console.WriteLine("PASS "+n+" layout workflow checks");
 RuleSlabTests.Run();
 }}
