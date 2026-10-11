using System;
using System.Linq;
using System.Collections.Generic;
using Axisnetextr;
static class FloorSyncChecks
{
    static int count;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;}
    static void Throws(Action action,string name){bool threw=false;try{action();}catch(InvalidOperationException){threw=true;}Check(threw,name);}
    static ArrangementScheme Scheme(){return new ArrangementScheme{ConfirmedStamp="old",Floors=new List<ArrangementFloor>{new ArrangementFloor{SourceId="1",Name="一层",Bottom=0,Top=3000,ViewId="old1"},new ArrangementFloor{SourceId="2",Name="二层",Bottom=3000,Top=6000,ViewId="old2"}}};}
    static List<ArrangementHostFloor> Hosts(){return new List<ArrangementHostFloor>{new ArrangementHostFloor{Id="old1",Name="一层",Bottom=0,Top=3300},new ArrangementHostFloor{Id="old2",Name="二层",Bottom=3300,Top=6600}};}
    public static void Run()
    {
        var s=Scheme();var hosts=Hosts();var plan=ArrangementEngine.PlanFloorSync(s,hosts);
        Check(plan.Count==2&&plan.All(r=>r.ExistingId==null),"mismatched host elevations produce explicit new target plan");
        Check(plan[0].Name.Contains("0,3000")&&plan[1].Name.Contains("3000,6000"),"new floor names expose elevation range");
        int id=0;Func<ArrangementFloorSync,ArrangementHostFloor> create=row=>{var h=new ArrangementHostFloor{Id="new"+(++id),Name=row.Name,Bottom=row.Bottom,Top=row.Top};hosts.Add(h);return h;};
        Check(ArrangementEngine.ApplyFloorSync(s,plan,create,h=>hosts.Remove(h))==2,"sync creates both targets and maps scheme");
        Check(s.Floors[0].ViewId=="new1"&&s.Floors[1].ViewId=="new2"&&s.ConfirmedStamp==null,"new mappings invalidate old confirmation");
        Check(hosts.Single(h=>h.Id=="old1").Top==3300&&hosts.Single(h=>h.Id=="old2").Bottom==3300,"original host floors remain untouched");
        s.ConfirmedStamp="current";plan=ArrangementEngine.PlanFloorSync(s,hosts);Check(ArrangementEngine.ApplyFloorSync(s,plan,create,h=>hosts.Remove(h))==0&&hosts.Count==4&&s.ConfirmedStamp=="current","repeated sync reuses matching targets without duplicates");
        s=Scheme();hosts=Hosts();s.Floors[0].Bottom=hosts[0].Bottom;s.Floors[0].Top=hosts[0].Top;plan=ArrangementEngine.PlanFloorSync(s,hosts);Check(plan[0].ExistingId=="old1","adopting host elevations reuses selected floor");
        s=Scheme();hosts=Hosts();plan=ArrangementEngine.PlanFloorSync(s,hosts);int calls=0;var added=new List<ArrangementHostFloor>();
        Throws(()=>ArrangementEngine.ApplyFloorSync(s,plan,row=>{if(++calls==2)throw new InvalidOperationException("simulated host failure");var h=new ArrangementHostFloor{Id="temp",Name=row.Name,Bottom=row.Bottom,Top=row.Top};added.Add(h);return h;},h=>added.Remove(h)),"second create failure is surfaced");
        Check(added.Count==0&&s.Floors[0].ViewId=="old1"&&s.Floors[1].ViewId=="old2","failure rolls back new floors and keeps mappings");
        Throws(()=>ArrangementEngine.ApplyFloorSync(s,plan,row=>{var h=new ArrangementHostFloor{Id="bad",Name=row.Name,Bottom=row.Bottom,Top=row.Top+1};added.Add(h);return h;},h=>added.Remove(h)),"wrong native readback fails synchronization");
        Check(added.Count==0&&s.Floors[0].ViewId=="old1","readback failure also rolls back");
        s.Floors[1].ViewId="old1";Throws(()=>ArrangementEngine.PlanFloorSync(s,hosts),"duplicate target mapping rejected before creation");
        s=Scheme();s.Floors[0].Top=3000.5;Throws(()=>ArrangementEngine.PlanFloorSync(s,hosts),"fractional host millimetres rejected");
        s=Scheme();s.Floors[0].Top=double.NaN;Throws(()=>ArrangementEngine.PlanFloorSync(s,hosts),"nonfinite host elevations rejected");
        s=Scheme();s.Floors[0].Top=0;Throws(()=>ArrangementEngine.PlanFloorSync(s,hosts),"zero height floor rejected");
        Console.WriteLine("PASS "+count+" floor synchronization checks");
    }
}
