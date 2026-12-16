using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;

namespace Hammer {
    public class Feature {
        public int[] Rect;
        public string Color, Offsets;
        public double Similarity;
        public bool Reverse;
        public int SourceAddress, SourceLine;
    }
    public struct PixelRule {
        public int X,Y,R,G,B; public bool Negative;
        public PixelRule(int x,int y,string color) {
            X=x;Y=y;Negative=color.StartsWith("-");
            int c=Convert.ToInt32(color.TrimStart('-'),16);
            // 按键精灵 COLOR 和早柚的颜色以 BBGGRR 表示。
            R=c&255;G=(c>>8)&255;B=(c>>16)&255;
        }
    }
    public sealed class PixelFrame : IDisposable {
        public readonly Bitmap Bitmap;
        BitmapData locked;
        readonly bool ownsBitmap;
        public PixelFrame(Bitmap bmp):this(bmp,true){}
        internal PixelFrame(Bitmap bmp,bool ownsBitmap) {
            this.ownsBitmap=ownsBitmap;
            Bitmap=bmp; locked=bmp.LockBits(new Rectangle(0,0,bmp.Width,bmp.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        }
        internal unsafe Bitmap CopyPixels() {
            if(locked==null)throw new ObjectDisposedException("PixelFrame");
            var output=new Bitmap(Bitmap.Width,Bitmap.Height,PixelFormat.Format32bppArgb);
            try {
                var target=output.LockBits(new Rectangle(0,0,output.Width,output.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                try {
                    for(int y=0;y<output.Height;y++) {
                        int* source=(int*)((byte*)locked.Scan0+y*locked.Stride);
                        int* dest=(int*)((byte*)target.Scan0+y*target.Stride);
                        for(int x=0;x<output.Width;x++)dest[x]=source[x];
                    }
                } finally {output.UnlockBits(target);}
                return output;
            } catch {output.Dispose();throw;}
        }
        public static PixelRule[] Rules(Feature f) {
            var rules=new List<PixelRule>{new PixelRule(0,0,f.Color)};
            foreach(string part in f.Offsets.Split(',')) {
                if(string.IsNullOrWhiteSpace(part))continue;
                var p=part.Split('|'); if(p.Length!=3) throw new Exception("错误的颜色特征："+part);
                rules.Add(new PixelRule(int.Parse(p[0]),int.Parse(p[1]),p[2]));
            }
            return rules.ToArray();
        }
        public unsafe bool Light(int x,int y){byte* p=(byte*)locked.Scan0+y*locked.Stride+x*4;return p[0]>210&&p[1]>210&&p[2]>210;}
        public unsafe bool Dark(int x,int y,int threshold) {
            byte* p=(byte*)locked.Scan0+y*locked.Stride+x*4;return p[0]<threshold&&p[1]<threshold&&p[2]<threshold;
        }
        public unsafe bool RevealGold(int x,int y,int minimum=200) {
            byte* p=(byte*)locked.Scan0+y*locked.Stride+x*4;
            int b=p[0],g=p[1],r=p[2];
            return r>=minimum&&g>=(minimum==200?145:126)&&b<173&&r-g>=13&&g-b>=35;
        }
        public unsafe bool Orange(int x,int y) {
            byte* p=(byte*)locked.Scan0+y*locked.Stride+x*4;
            int b=p[0],g=p[1],r=p[2];
            return r>175&&g>85&&g<210&&b<160&&r>g*1.18&&g>b*1.25;
        }
        internal unsafe bool OwnMark(int seat) {
            int y=192+seat*160;
            if(y<0||y>=Bitmap.Height||Bitmap.Width<=164)return false;
            byte* row=(byte*)locked.Scan0+y*locked.Stride;
            for(int x=153;x<164;x++) {
                byte* p=row+x*4;
                int b=p[0],g=p[1],r=p[2];
                if(r<205||g<60||g>177||b>85)return false;
            }
            return true;
        }
        unsafe bool Matches(int x,int y,PixelRule p,int tolerance) {
            x+=p.X;y+=p.Y;
            if(x<0||y<0||x>=Bitmap.Width||y>=Bitmap.Height)return false;
            byte* pixel=(byte*)locked.Scan0+y*locked.Stride+x*4;
            bool match=Math.Abs(pixel[0]-p.B)<=tolerance&&Math.Abs(pixel[1]-p.G)<=tolerance&&Math.Abs(pixel[2]-p.R)<=tolerance;
            return p.Negative?!match:match;
        }
        internal unsafe bool IsLightGray(int x,int y) {
            byte* pixel=(byte*)locked.Scan0+y*locked.Stride+x*4;
            return pixel[2]>=145&&Math.Abs(pixel[2]-pixel[1])<=18&&Math.Abs(pixel[2]-pixel[0])<=18;
        }
        internal unsafe bool HasLeftColorEdge(int x,int y,int minimum) {
            byte* edge=(byte*)locked.Scan0+y*locked.Stride+x*4;
            byte* outside=edge-2*4;
            return Math.Abs(edge[0]-outside[0])>=minimum||Math.Abs(edge[1]-outside[1])>=minimum||Math.Abs(edge[2]-outside[2])>=minimum;
        }
        public Point? Find(Feature f,int? minX=null,bool leftmost=false,int? minY=null,int? maxY=null,
            int? tolerance=null,Func<int,int,bool> accept=null) {
            var rules=Rules(f); int tol=tolerance??(int)Math.Round(255*(1-f.Similarity));
            int x1=Math.Max(0,minX??f.Rect[0]), y1=Math.Max(0,Math.Max(f.Rect[1],minY??f.Rect[1]));
            int x2=Math.Min(Bitmap.Width-1,f.Rect[2]), y2=Math.Min(Bitmap.Height-1,Math.Min(f.Rect[3],maxY??f.Rect[3]));
            // OCR 用最左边数字，避免跨行扫描次序影响连接顺序。
            if(leftmost) {
                for(int x=x1;x<=x2;x++) for(int y=y1;y<=y2;y++) {
                    bool ok=true;foreach(var p in rules)if(!Matches(x,y,p,tol)){ok=false;break;}
                    if(ok&&(accept==null||accept(x,y)))return new Point(x,y);
                }
            } else {
                for(int iy=y1;iy<=y2;iy++) for(int ix=x1;ix<=x2;ix++) {
                    int x=f.Reverse?x2-(ix-x1):ix,y=f.Reverse?y2-(iy-y1):iy;
                    bool ok=true;foreach(var p in rules)if(!Matches(x,y,p,tol)){ok=false;break;}
                    if(ok&&(accept==null||accept(x,y)))return new Point(x,y);
                }
            }
            return null;
        }
        public long? ReadNumber(Dictionary<string,Feature> digits) {
            int x=1483; string result="";
            for(int count=0;count<10;count++) {
                int min=1829, digit=-1;
                for(int n=0;n<10;n++) {
                    var p=Find(digits[n.ToString()],x,true);
                    if(p.HasValue&&p.Value.X<min){min=p.Value.X;digit=n;}
                }
                if(digit<0)break;
                result+=digit.ToString(); x=min+4;
            }
            long value;return long.TryParse(result,out value)?(long?)value:null;
        }
        public void Dispose(){
            if(locked==null)return;
            Bitmap.UnlockBits(locked);locked=null;
            if(ownsBitmap)Bitmap.Dispose();
        }
    }
    public class PatternLibrary {
        public Dictionary<string,Feature> Patterns,Digits;
        public List<GlyphTemplate> Glyphs;public FinanceGlyphs Finance;public ActivityEntryTemplate ActivityEntry;public BidInputTemplate BidInput;
        public PatternLibrary(string root) {
            ActivityEntry=ActivityEntryTemplate.Load(root);BidInput=BidInputTemplate.Load(root);Finance=FinanceGlyphs.Load(root);
            Patterns=Settings.Json.Deserialize<Dictionary<string,Feature>>(EmbeddedAssets.ReadText(root,"data/patterns.json","Hammer.Assets.patterns.json"));
            Digits=Settings.Json.Deserialize<Dictionary<string,Feature>>(EmbeddedAssets.ReadText(root,"data/digits.json","Hammer.Assets.digits.json"));
            Glyphs=Settings.Json.Deserialize<List<GlyphTemplate>>(EmbeddedAssets.ReadText(root,"data/glyphs.json","Hammer.Assets.glyphs.json"));
            foreach(var glyph in Glyphs)if(glyph.Digit<0||glyph.Digit>9||glyph.Mask==null||glyph.Mask.Length!=384||glyph.Mask.Any(c=>c!='0'&&c!='1'))throw new Exception("数字字形数据损坏");
            if(Patterns==null||Digits==null||Digits.Count!=10)throw new Exception("识别数据不完整");
            foreach(var f in Patterns.Values.Concat(Digits.Values)) {
                if(f.Rect==null||f.Rect.Length!=4||f.Similarity<0||f.Similarity>1)throw new Exception("识别区域或相似度错误");
                PixelFrame.Rules(f);
            }
        }
    }
}
