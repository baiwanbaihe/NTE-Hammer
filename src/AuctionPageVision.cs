using System;

namespace Hammer {
    // Fixed 1920×1080 title masks, sampled from recorded auction and result frames.
    internal static class AuctionPageVision {
        static readonly string[] roundMasks={
            "0008711f13f13f1071071071071871071071071070000",
            "0001f03f87fc31c01c0380380700e01c03fc7fc3fc000",
            "0003f83fc3f80700e01f00f801c01c31c7fc3f81f0000",
            "0000780780f80f81f81b83b83b87fe7fe7fe038018000",
            "0003f83fc3f87807e07f87fc31c01c11c7fc3f81f0000",
            "0000700f00e01c01f03f83fc79e70e71e3fc3f80f0000"
        };
        static readonly int[][] roundRows=Array.ConvertAll(roundMasks,mask=>{
            var rows=new int[15];
            for(int i=0;i<rows.Length;i++)rows[i]=Convert.ToInt32(mask.Substring(i*3,3),16);
            return rows;
        });
        static int Bits(int value) {
            int count=0;
            while(value!=0){value&=value-1;count++;}
            return count;
        }
        static int LightAt(PixelFrame frame,int left,int top,int width,int height,int step) {
            int count=0;
            for(int y=top;y<top+height;y+=step)
                for(int x=left;x<left+width;x+=step)
                    if(frame.Light(x,y))count++;
            return count;
        }
        internal static int? ReadRound(PixelFrame frame) {
            // Require glyphs on both sides of the round number.
            if(LightAt(frame,841,169,30,33,2)<45||LightAt(frame,990,169,32,33,2)<45)return null;
            var observed=new int[15];
            for(int row=0;row<observed.Length;row++)
                for(int col=0;col<12;col++)
                    observed[row]=observed[row]*2+(LightAt(frame,936+col*2,171+row*2,2,2,1)>=2?1:0);
            int best=Int32.MaxValue,second=Int32.MaxValue,round=0;
            for(int index=0;index<roundRows.Length;index++){
                int difference=0;
                for(int row=0;row<observed.Length;row++)difference+=Bits(observed[row]^roundRows[index][row]);
                if(difference<best){second=best;best=difference;round=index+1;}
                else second=Math.Min(second,difference);
            }
            return best<=13&&second-best>=8?(int?)round:null;
        }
        internal static bool IsSettlement(PixelFrame frame) {
            int brightRow=0;
            for(int col=0;col<24;col++)
                brightRow=brightRow*2+(LightAt(frame,75+col*10,148,10,8,2)>=6?1:0);
            return Bits(brightRow^0x3CA2DF)<=4;
        }
    }
}
