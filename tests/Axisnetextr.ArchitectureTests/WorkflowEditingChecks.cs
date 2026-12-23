using System;
using System.Linq;
using Axisnetextr;

static class WorkflowEditingChecks
{
    static int count;
    static void Check(bool value,string name){if(!value)throw new Exception(name);count++;}
    public static void Run()
    {
        var rows=ArchitecturalWorkflow.InventoryCategories.Select(category=>new FloorInventoryEntry{Category=category,State="已核对",Note="核对依据"}).ToList();
        Check(ArchitecturalWorkflow.InventoryComplete(rows),"complete inventory accepted");
        rows[0].State="待补充";Check(!ArchitecturalWorkflow.InventoryComplete(rows),"pending category blocks completion");
        rows[0].State="不适用";rows[0].Note="";Check(!ArchitecturalWorkflow.InventoryComplete(rows),"not applicable needs reason");
        rows[0].Note="本层没有";Check(ArchitecturalWorkflow.InventoryComplete(rows),"explained exception accepted");
        rows[0].Category=rows[1].Category;Check(!ArchitecturalWorkflow.InventoryComplete(rows),"duplicate category cannot replace missing category");
        Check(!ArchitecturalWorkflow.InventoryComplete(null),"null inventory incomplete");
        var a=new ArrangementMember{Kind="wall",Thickness=180,Material="C35",SeismicGrade=2,Reviewed=true};
        var b=new ArrangementMember{Kind="slab"};
        var c=new ArrangementMember{Kind="wall",Locked=true,Thickness=160,Reviewed=true};
        var members=new[]{a,b,c};
        Check(ArrangementEngine.ApplyParameters(members,200,150,"C30",3,false)==1,"fill only changes missing fields");
        Check(a.Thickness==180&&a.Material=="C35"&&a.SeismicGrade==2&&a.Reviewed,"explicit exceptions retained");
        Check(b.Thickness==150&&b.Material=="C30"&&!b.SeismicGrade.HasValue&&!b.Reviewed,"slab does not receive wall grade");
        Check(c.Thickness==160&&c.Material==null&&c.Reviewed,"locked member untouched");
        Check(ArrangementEngine.ApplyParameters(members,200,null,"C30",3,true)==1&&!a.Reviewed&&a.Thickness==200,"explicit overwrite invalidates changed member review");
        bool rejected=false;try{ArrangementEngine.ApplyParameters(members,210,double.NaN,null,null,true);}catch(InvalidOperationException){rejected=true;}
        Check(rejected&&a.Thickness==200,"invalid batch rejected before mutation");
        Check(ArrangementEngine.ApplyParameters(members,null,null,null,null,true)==0,"empty batch is no-op");
        var p=new ArchitecturalProject();p.Sources.Add(new DrawingSource{Id="f",Inventory=rows});
        string before=ArchitecturalWorkflow.Stamp(p);rows[0].Note="新的设备要求";
        Check(before!=ArchitecturalWorkflow.Stamp(p),"handoff edits invalidate architecture fingerprint");
        Console.WriteLine("PASS "+count+" workflow editing checks");
    }
}
