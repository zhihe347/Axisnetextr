using System.Collections.Generic;
namespace Axisnetextr
{
    public sealed class DrawingInteractionState
    {
        public string FloorId {get;set;}
        public string SelectedId {get;set;}
        public string Path {get;set;}
        public string Mode {get;set;}
        public string Kind {get;set;}
        public int Step {get;set;}
        public double Scale {get;set;}
        public double OffsetX {get;set;}
        public double OffsetY {get;set;}
        public List<double> Points {get;set;}=new List<double>();
    }
}
