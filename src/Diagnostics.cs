using System;
using System.Drawing;
using System.Drawing.Imaging;
namespace Hammer {
    public static class Diagnostics {
        public static string Inspect(string path,PatternLibrary library){using(var src=new Bitmap(path)){
            if(src.Width!=1920||src.Height!=1080)throw new Exception("诊断截图必须为 1920×1080，不能含窗口边框。");
            var bitmap=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(bitmap))g.DrawImageUnscaled(src,0,0);
            using(var frame=new PixelFrame(bitmap)){string details;var n=GlyphOcr.Read(frame,library.Glyphs,out details);string text="估价/整仓价值："+(n.HasValue?n.ToString():"未通过完整校验")+"\r\n字形校验："+details+"\r\n原版稀疏特征读数："+frame.ReadNumber(library.Digits)+"\r\n识别命中：\r\n";int found=0;
                foreach(var pair in library.Patterns){var p=frame.Find(pair.Value);if(p.HasValue){text+=pair.Key+" @ "+p.Value.X+","+p.Value.Y+"\r\n";found++;}}
                var bid=BidInputVision.Read(frame,library.BidInput);text+="\r\n报价键盘："+bid.Open+"；实读金额："+(bid.Value.HasValue?bid.Value.ToString():"未知")+"；"+bid.Detail+"\r\n";
                double score;var title=ActivityEntryVision.Find(frame,library.ActivityEntry,out score);text+="\r\n活动入口文字匹配："+(title.HasValue?title.Value.ToString():"未找到")+"，得分 "+score.ToString("F3")+"\r\n";
                return text+(found==0?"无匹配特征":"特征命中仅用于诊断，流程还会结合前后状态判断。");
            }
        }}
    }
}
