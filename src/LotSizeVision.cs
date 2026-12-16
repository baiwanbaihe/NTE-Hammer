using System.Drawing;
namespace Hammer {
    public enum LotSize { Low, Medium, High }
    internal interface IGridProbe {
        Point? FindGridFeature(string id,int firstY,int lastY);
        GridScroll? ReadGridScroll();
    }
    internal struct GridScroll {
        internal readonly int Start,End;
        internal GridScroll(int start,int end){Start=start;End=end;}
        // Coordinates are relative to the saved grid crop. The arrows are outside these bounds.
        internal bool AtTop {get{return Start<=24;}}
        internal bool AtBottom {get{return End>=549;}}
        internal int FirstRowAfterSeven(GridScroll top) {
            int offset=(Start-top.Start)*(LotSizeVision.Bottom-LotSizeVision.Top)/(End-Start+1);
            return System.Math.Max(LotSizeVision.Top,LotSizeVision.Row8-offset);
        }
    }
    internal static class LotSizeVision {
        // The 10-column grid starts near y=213; the visible pitch is roughly 56.5px.
        internal const int Top=210, Bottom=778, Row2=269, Row8=609;
        internal static readonly string[] FeatureIds={"p43264","p43269","p43274","p43279","p43284","p43289"};
        // Slot frames start just inside these grid-column boundaries. The dark UI
        // border used to pass the original 0.7 similarity even on an empty slot.
        internal static Point? FindSlotEdge(PixelFrame frame,Feature feature,int firstY,int lastY) {
            const int firstColumn=1315, columnCount=10, maxOffset=16;
            const double pitch=56.6;
            return frame.Find(feature,minY:firstY,maxY:System.Math.Min(lastY,FinanceVision.Grid.Bottom-1-maxOffset),
                tolerance:24,accept:(x,y)=>{
                    int column=(int)System.Math.Round((x-firstColumn)/pitch);
                    return column>=0&&column<columnCount&&System.Math.Abs(x-(firstColumn+column*pitch))<=5
                        &&frame.HasLeftColorEdge(x,y,20);
                });
        }
        internal static GridScroll? ReadScroll(PixelFrame frame) {
            const int thumbX=575, trackTop=18, trackBottom=553;
            var grid=FinanceVision.Grid;
            int start=trackTop;
            for(int y=trackTop;y<=trackBottom+1;y++){
                if(y<=trackBottom&&frame.IsLightGray(grid.X+thumbX,grid.Y+y))continue;
                if(y-start>=185&&y-start<=245)return new GridScroll(start,y-1);
                start=y+1;
            }
            return null;
        }
        internal static string Name(LotSize size){
            return size==LotSize.Low?"少":(size==LotSize.High?"多":"中等");
        }
    }
}
