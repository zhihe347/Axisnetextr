using System;
using System.Linq;
using Axisnetextr;
static class CornerPanelChecks
{
    public static void Run()
    {
        int count=0;Action<bool,string> check=(ok,name)=>{if(!ok)throw new Exception(name);count++;};
        foreach(int x in new[]{-1,1})foreach(int y in new[]{-1,1})foreach(bool reverse in new[]{false,true})
        {
            var s=new ArrangementScheme();s.Floors.Add(new ArrangementFloor{SourceId="f"});
            var h=new ArrangementMember{FloorId="f",Kind="wall",Thickness=200,Coordinates=reverse?(x*2000)+",0,0,0":"0,0,"+(x*2000)+",0"};
            var v=new ArrangementMember{FloorId="f",Kind="wall",Thickness=300,Coordinates="0,0,0,"+(y*2000)};s.Members.Add(h);s.Members.Add(v);
            var g=ArrangementEngine.PanelGeometry(s,h);check(g[reverse?2:0]==-x*150,"outer L quarter closed in all orientations");
            check(ArrangementEngine.PanelGeometry(s,v).SequenceEqual(ArrangementEngine.Geometry(s,v)),"only one wall extends");
            check(ArrangementEngine.Geometry(s,h)[reverse?2:0]==0,"source axis preserved");
            v.Included=false;check(ArrangementEngine.PanelGeometry(s,h).SequenceEqual(ArrangementEngine.Geometry(s,h)),"excluded wall cannot extend corner");v.Included=true;
            h.Locked=true;check(ArrangementEngine.PanelGeometry(s,h).SequenceEqual(ArrangementEngine.Geometry(s,h)),"locked wall geometry preserved");h.Locked=false;
            v.Coordinates="0,50,0,2000";check(ArrangementEngine.PanelGeometry(s,h).SequenceEqual(ArrangementEngine.Geometry(s,h)),"real clearance retained");
        }
        Console.WriteLine("PASS "+count+" native corner geometry checks");
    }
}
