using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
namespace Hammer {
    public class GlyphTemplate {public int Digit;public string Mask;}
    public sealed class GlyphOcr {
        public const int Width=16,Height=24;
        public static List<Rectangle> Segment(PixelFrame frame,Rectangle? area=null) {
            var box=area??Rectangle.FromLTRB(1483,138,1829,197);
            var result=new List<Rectangle>();int start=-1;
            for(int x=box.Left;x<=box.Right;x++) {
                bool on=false;if(x<box.Right)for(int y=box.Top;y<box.Bottom;y++)if(frame.Orange(x,y)){on=true;break;}
                if(on&&start<0)start=x;
                if(!on&&start>=0) {
                    int top=box.Bottom,bottom=box.Top-1;
                    for(int sx=start;sx<x;sx++)for(int y=box.Top;y<box.Bottom;y++)if(frame.Orange(sx,y)){top=Math.Min(top,y);bottom=Math.Max(bottom,y);}
                    if(bottom-top+1>=12)result.Add(Rectangle.FromLTRB(start,top,x,bottom+1));
                    start=-1;
                }
            }
            return result;
        }
        public static string Normalize(PixelFrame frame,Rectangle r) {
            var b=new StringBuilder(Width*Height);
            for(int y=0;y<Height;y++)for(int x=0;x<Width;x++) {
                int sx=r.X+Math.Min(r.Width-1,(int)((x+0.5)*r.Width/Width));
                int sy=r.Y+Math.Min(r.Height-1,(int)((y+0.5)*r.Height/Height));
                b.Append(frame.Orange(sx,sy)?'1':'0');
            }
            return b.ToString();
        }
        public static long? Read(PixelFrame frame,List<GlyphTemplate> templates,out string detail,Rectangle? area=null) {
            var boxes=Segment(frame,area);string digits="";detail="";
            if(boxes.Count==0||boxes.Count>9){detail="数字分割数量异常："+boxes.Count;return null;}
            foreach(var box in boxes) {
                string mask=Normalize(frame,box);var scores=new double[10];
                for(int d=0;d<10;d++) {
                    scores[d]=1;
                    foreach(var template in templates.Where(t=>t.Digit==d)) {
                        int diff=0;for(int i=0;i<mask.Length;i++)if(mask[i]!=template.Mask[i])diff++;
                        scores[d]=Math.Min(scores[d],(double)diff/mask.Length);
                    }
                }
                int best=Enumerable.Range(0,10).OrderBy(d=>scores[d]).First();double runner=Enumerable.Range(0,10).Where(d=>d!=best).Min(d=>scores[d]);
                detail+=best+"("+scores[best].ToString("F3")+", gap="+(runner-scores[best]).ToString("F3")+") ";
                if(scores[best]>0.20||runner-scores[best]<0.035)return null;
                digits+=best.ToString();
            }
            long value;if(!long.TryParse(digits,out value))return null;return value;
        }
        public static void Train(string specification,string root) {
            var samples=Settings.Json.Deserialize<Dictionary<string,string>>(File.ReadAllText(specification,Encoding.UTF8));
            var templates=new List<GlyphTemplate>();
            foreach(var sample in samples)using(var bmp=new Bitmap(sample.Key)) {
                var copy=new Bitmap(bmp.Width,bmp.Height,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(copy))g.DrawImageUnscaled(bmp,0,0);
                using(var frame=new PixelFrame(copy)) {
                    var boxes=Segment(frame);if(boxes.Count!=sample.Value.Length)throw new Exception("标注数字数量与分割数量不同："+sample.Key+" expected "+sample.Value.Length+" got "+boxes.Count);
                    for(int i=0;i<boxes.Count;i++)templates.Add(new GlyphTemplate{Digit=sample.Value[i]-'0',Mask=Normalize(frame,boxes[i])});
                }
            }
            if(templates.Select(x=>x.Digit).Distinct().Count()!=10)throw new Exception("字形样本不含全部 0–9");
            File.WriteAllText(Path.Combine(root,"data/glyphs.json"),Settings.Json.Serialize(templates),new UTF8Encoding(false));
        }
    }
}
