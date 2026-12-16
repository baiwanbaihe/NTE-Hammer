using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace Hammer {

    public sealed class FinanceReading {
        public long? Wallet,EntryFee,DealPrice,FruitReward,SaleQuote;
        internal static long? AdmissionCost(long? before,long? after,long? quote) {
            long? debit=before-after;
            long? amount=debit??quote;
            if(quote.HasValue&&debit.HasValue&&quote!=debit)return null;
            return amount==0||amount==5000||amount==20000?amount:null;
        }
    }

    public sealed class FinanceGlyphs {
        public List<GlyphTemplate> Wallet,Fee;
        public static FinanceGlyphs Load(string root){
            return Settings.Json.Deserialize<FinanceGlyphs>(EmbeddedAssets.ReadText(root,"data/finance-glyphs.json","Hammer.Assets.finance-glyphs.json"));
        }
    }
    internal static class FinanceVision {
        internal static readonly Rectangle EntryPrompt=new Rectangle(615,475,690,102);
        internal static readonly Rectangle FeeNumber=new Rectangle(978,498,126,38);
        internal static readonly Rectangle SettlementSaleValue=new Rectangle(1435,862,189,35);
        internal static readonly Rectangle SettlementReward=new Rectangle(942,980,276,60);
        internal static readonly Rectangle StockValue=new Rectangle(1562,188,224,38);
        internal static readonly Rectangle Grid=new Rectangle(1312,206,585,572);
        internal static Rectangle? Wallet(string scene) {
            if(scene=="lobby")return new Rectangle(1326,44,192,38);
            if(scene=="round")return new Rectangle(1687,46,178,36);
            if(scene=="settlement")return new Rectangle(1670,34,201,47);
            if(scene=="warehouse")return new Rectangle(1546,50,184,40);
            return null;
        }
        internal static bool ScreenMatches(Bitmap screenshot,string scene,PatternLibrary library){
            using(var f=new PixelFrame(new Bitmap(screenshot))){
                if(scene=="lobby")return f.Find(library.Patterns["p42165"]).HasValue&&f.Find(library.Patterns["p42259"]).HasValue;
                if(scene=="round")return f.Find(library.Patterns["p42982"]).HasValue&&!BidInputVision.Read(f,library.BidInput).Open;
                if(scene=="settlement")return f.Find(library.Patterns["p42905"]).HasValue;
                if(scene=="warehouse"){
                    // The warehouse heading on the left and the orange valuation on the right are independent.
                    int heading=0;
                    for(int y=46;y<78;y+=2)for(int x=108;x<225;x+=2)if(f.Light(x,y))heading++;
                    string detail;
                    return heading>=115&&GlyphOcr.Read(f,library.Glyphs,out detail,StockValue).HasValue;
                }
                return false;
            }
        }
        internal static long? ReadWallet(Bitmap bitmap,FinanceGlyphs glyphs) {
            return ReadNumber(bitmap,glyphs==null?null:glyphs.Wallet,false);
        }
        static long? ReadNumber(Bitmap bitmap,List<GlyphTemplate> glyphs,bool dark) {
            if(glyphs==null||glyphs.Count==0)return null;
            // Convert only the prompt's dark ink to white; all other OCR paths read native pixels.
            using(var canvas=new Bitmap(bitmap.Width,bitmap.Height,PixelFormat.Format32bppArgb)){
                if(dark){
                    for(int y=0;y<canvas.Height;y++)for(int x=0;x<canvas.Width;x++){
                        Color c=bitmap.GetPixel(x,y);
                        canvas.SetPixel(x,y,c.R<95&&c.G<95&&c.B<95?Color.White:Color.Black);
                    }
                } else using(var g=Graphics.FromImage(canvas))g.DrawImageUnscaled(bitmap,0,0);
                using(var frame=new PixelFrame(new Bitmap(canvas))){
                    var read=BidInputVision.ReadDisplayedAmount(frame,new BidInputTemplate{Glyphs=glyphs},
                        new Rectangle(0,0,canvas.Width,canvas.Height),"资产/费用；",wallet:true);
                    return read.Empty?null:read.Value;
                }
            }
        }
        internal static long? MatchEntryQuote(Bitmap frame, FinanceGlyphs glyphs) {
            if(glyphs==null)return null;
            // Recorded prompt layouts differ by 20px vertically. Validate the pale
            // band and printed prefix at the same offset as the numeric crop.
            var templates=(glyphs.Fee??new List<GlyphTemplate>()).Concat(glyphs.Wallet??new List<GlyphTemplate>()).ToList();
            foreach(int offset in new[]{0,20}){
                if(!new[]{600,680,1260,1300}.All(x=>{
                    Color c=frame.GetPixel(x,552+offset);return c.R>=220&&c.G>=220&&c.B>=220;
                }))continue;
                int marks=0;
                for(int y=502+offset;y<531+offset;y++)for(int x=630;x<665;x++){
                    Color c=frame.GetPixel(x,y);if(c.R<90&&c.G<90&&c.B<90)marks++;
                }
                if(marks<120)continue;
                var area=FeeNumber;area.Offset(0,offset);
                using(var crop=frame.Clone(area,PixelFormat.Format32bppArgb)){
                    var fee=ReadNumber(crop,templates,true);
                    if(FinanceReading.AdmissionCost(null,null,fee).HasValue)return fee;
                }
            }
            return null;
        }
        internal static long? ReadFruitReward(Bitmap crop,BidInputTemplate template,long? deal,long? lotValue) {
            if(!deal.HasValue||!lotValue.HasValue||template==null)return null;
            long loss=deal.Value-lotValue.Value;
            if(loss<=0)return 0;
            using(var frame=new PixelFrame(new Bitmap(crop))) {
                int start=0;
                for(;start<crop.Width;start++){
                    int bright=0;
                    for(int y=0;y<crop.Height;y++)if(frame.Light(start,y))bright++;
                    if(bright>=5)break;
                }
                if(start>=crop.Width)return null;
                var rect=new Rectangle(start,0,crop.Width-start,crop.Height);
                var read=BidInputVision.ReadDisplayedAmount(frame,template,rect,"奖励金；",settled:true);
                if(read.Empty||!read.Value.HasValue||read.Value<=0)return null;
                long reward=read.Value.Value;
                // Match both standard and Welfare Plenty settlement rules.
                return Math.Abs(reward-loss/10)<=1||Math.Abs(reward-loss*3/10)<=1?(long?)reward:null;
            }
        }
        internal static long? ReadStock(Bitmap frame,List<GlyphTemplate> glyphs) {
            using(var pixel=new PixelFrame(new Bitmap(frame))){
                string detail;
                return GlyphOcr.Read(pixel,glyphs,out detail,StockValue);
            }
        }

    }
}
