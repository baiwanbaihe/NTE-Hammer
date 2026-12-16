using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
namespace Hammer {
    public sealed class BidInputState {
        public bool Open,Empty;public long? Value;public string Detail;
        public static BidInputState Closed(){return new BidInputState{Detail="数字键盘未打开"};}
        public static BidInputState Number(long n){return new BidInputState{Open=true,Value=n,Empty=n==0,Detail=n.ToString()};}
    }
    public sealed class BidInputTemplate {
        public int[] ProbeRect,ValueRect;public string ProbeMask,Source;
        public int DarkThreshold=110;public double ProbeScore=0.90;
        public List<GlyphTemplate> Glyphs;
        public void Validate(){if(ProbeRect==null||ProbeRect.Length!=4||ValueRect==null||ValueRect.Length!=4||ProbeMask==null||ProbeMask.Length!=ProbeRect[2]*ProbeRect[3]||Glyphs==null||Glyphs.Select(g=>g.Digit).Distinct().Count()!=10)throw new Exception("报价输入识别数据不完整");foreach(var g in Glyphs)if(g.Mask==null||g.Mask.Length!=384)throw new Exception("报价字形格式错误");}
        public static BidInputTemplate Load(string root){var t=Settings.Json.Deserialize<BidInputTemplate>(EmbeddedAssets.ReadText(root,"data/bid-input.json","Hammer.Assets.bid-input.json"));t.Validate();return t;}
    }
    public static class BidInputVision {
        static Rectangle Rect(int[] r){return new Rectangle(r[0],r[1],r[2],r[3]);}
        public static bool IsOpen(PixelFrame f,BidInputTemplate t,out double score) {
            score=0;if(t==null)return false;var r=Rect(t.ProbeRect);int wrong=0;
            for(int y=0;y<r.Height;y++)for(int x=0;x<r.Width;x++)if(f.Dark(r.X+x,r.Y+y,t.DarkThreshold)!=(t.ProbeMask[y*r.Width+x]=='1'))wrong++;
            score=1-wrong/(double)t.ProbeMask.Length;return score>=t.ProbeScore;
        }
        sealed class GlyphPart {
            public int Label, PixelCount;
            public Rectangle Bounds;
        }

        // The italic comma can overlap a digit's X projection while remaining a separate shape.
        static List<GlyphPart> Segment(PixelFrame frame, Rectangle area, out int[] labels,int gold=0) {
            int width=area.Width, height=area.Height;
            labels=new int[width*height];
            for(int y=0;y<height;y++)for(int x=0;x<width;x++) {
                if(gold!=0?frame.RevealGold(area.X+x,area.Y+y,gold):frame.Light(area.X+x,area.Y+y))labels[y*width+x]=-1;
            }

            var parts=new List<GlyphPart>();
            var queue=new int[labels.Length];
            for(int seed=0;seed<labels.Length;seed++) {
                if(labels[seed]!=-1)continue;
                int label=parts.Count+1, size=1;
                labels[seed]=label;
                queue[0]=seed;
                int left=seed%width, right=left, top=seed/width, bottom=top;
                for(int i=0;i<size;i++) {
                    int x=queue[i]%width, y=queue[i]/width;
                    left=Math.Min(left,x);right=Math.Max(right,x);
                    top=Math.Min(top,y);bottom=Math.Max(bottom,y);
                    for(int ny=Math.Max(0,y-1);ny<=Math.Min(height-1,y+1);ny++) {
                        for(int nx=Math.Max(0,x-1);nx<=Math.Min(width-1,x+1);nx++) {
                            int next=ny*width+nx;
                            if(labels[next]!=-1)continue;
                            labels[next]=label;
                            queue[size++]=next;
                        }
                    }
                }
                parts.Add(new GlyphPart{Label=label,PixelCount=size,Bounds=Rectangle.FromLTRB(left,top,right+1,bottom+1)});
            }
            return parts;
        }

        static string Normalize(GlyphPart part,int[] labels,int width) {
            var r=part.Bounds;
            var mask=new StringBuilder(384);
            for(int y=0;y<24;y++)for(int x=0;x<16;x++) {
                int sx=r.X+Math.Min(r.Width-1,(int)((x+0.5)*r.Width/16));
                int sy=r.Y+Math.Min(r.Height-1,(int)((y+0.5)*r.Height/24));
                mask.Append(labels[sy*width+sx]==part.Label?'1':'0');
            }
            return mask.ToString();
        }

        static bool TrySplitAmount(List<GlyphPart> parts,List<GlyphPart> digits,out int separators) {
            separators=0;
            // Derive the line from the digit height. Commas are shorter and start near its baseline.
            var tallest=parts.OrderByDescending(part=>part.Bounds.Height).First().Bounds;
            if(tallest.Height<12)return false;
            int groupSize=0;
            foreach(var part in parts.OrderBy(part=>part.Bounds.Left+part.Bounds.Width/2)) {
                var r=part.Bounds;
                if(r.Width>=4&&r.Height>=tallest.Height*0.72&&Math.Abs(r.Top-tallest.Top)<=4&&Math.Abs(r.Bottom-tallest.Bottom)<=4) {
                    digits.Add(part);
                    groupSize++;
                    continue;
                }
                bool isComma=r.Height>=5&&r.Height<=tallest.Height*0.65&&r.Width>=3&&r.Width<=tallest.Height*0.6
                    && r.Top>=tallest.Top+tallest.Height*0.6&&r.Top<tallest.Bottom+2&&r.Bottom>=tallest.Bottom;
                if(!isComma||groupSize==0||groupSize>3||(separators>0&&groupSize!=3))return false;
                separators++;
                groupSize=0;
            }
            return digits.Count>0&&digits.Count<=9&&(separators==0||groupSize==3);
        }

        public static BidInputState Read(PixelFrame frame,BidInputTemplate template) {
            double score;
            if(!IsOpen(frame,template,out score))return BidInputState.Closed();
            return ReadDisplayedAmount(frame,template,Rect(template.ValueRect),"键盘得分 "+score.ToString("F3")+"；");
        }

        internal static BidInputState ReadDisplayedAmount(PixelFrame frame,BidInputTemplate template,Rectangle area,string detail,int gold=0,bool settled=false,bool wallet=false) {
            int[] labels;
            var parts=Segment(frame,area,out labels,gold);
            var result=new BidInputState{Open=true,Detail=detail};
            int noise=parts.Where(part=>part.PixelCount<=4).Sum(part=>part.PixelCount);
            parts.RemoveAll(part=>part.PixelCount<=4);
            if(parts.Count==0&&noise<=4) {
                result.Empty=true;result.Value=0;result.Detail+="空输入";
                return result;
            }
            if(parts.Count==0) {
                result.Detail+="数字分割失败";
                return result;
            }

            var digits=new List<GlyphPart>();
            int separators;
            if(!TrySplitAmount(parts,digits,out separators)) {
                result.Detail+="金额数字或千位分隔符布局无效";
                return result;
            }
            if(wallet&&(separators!=(digits.Count-1)/3||digits.Any(d=>d.Bounds.Height<15||d.Bounds.Height>30)))return result;
            if(settled&&(separators!=(digits.Count-1)/3||digits.Any(d=>d.Bounds.Height<20||d.Bounds.Height>38)
                ||digits.First().Bounds.Left>18))return result;
            if(gold!=0&&(separators!=(digits.Count-1)/3||digits.Any(d=>d.Bounds.Height<20||d.Bounds.Height>34)
                ||Math.Abs((digits.First().Bounds.Left+digits.Last().Bounds.Right)/2.0-area.Width/2.0)>10))return result;
            if(separators>0)result.Detail+="千位分隔符 "+separators+" 个；";

            var number=new StringBuilder();
            foreach(var digit in digits) {
                string mask=Normalize(digit,labels,area.Width);
                var scores=Enumerable.Repeat(1.0,10).ToArray();
                foreach(var glyph in template.Glyphs) {
                    int difference=0;
                    for(int i=0;i<384;i++)if(mask[i]!=glyph.Mask[i])difference++;
                    scores[glyph.Digit]=Math.Min(scores[glyph.Digit],difference/384.0);
                }
                var order=Enumerable.Range(0,10).OrderBy(d=>scores[d]).ToArray();
                int best=order[0];
                double gap=scores[order[1]]-scores[best];
                result.Detail+=best+"("+scores[best].ToString("F3")+",gap="+gap.ToString("F3")+") ";
                if(scores[best]>(gold!=0||settled||wallet?0.16:0.22)||gap<(gold!=0||settled||wallet?0.065:0.035))return result;
                number.Append(best);
            }
            long value;
            if(long.TryParse(number.ToString(),out value))result.Value=value;
            return result;
        }
        public static void Train(string root,string source) {
            // Keep the keypad-specific digit library when refreshing the clear-button probe.
            var t=BidInputTemplate.Load(root)??new BidInputTemplate {
                ProbeRect=new[]{946,945,62,38}, ValueRect=new[]{1120,744,390,54},
                Source="Initial calibration from estimate glyphs and the supplied keypad screenshot",
                Glyphs=Settings.Json.Deserialize<List<GlyphTemplate>>(EmbeddedAssets.ReadText(root,"data/glyphs.json","Hammer.Assets.glyphs.json"))
            };
            using(var image=new Bitmap(source)) {
                var copy=new Bitmap(image.Width,image.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(copy))g.DrawImageUnscaled(image,0,0);
                using(var f=new PixelFrame(copy)){var r=Rect(t.ProbeRect);var mask=new StringBuilder();for(int y=r.Top;y<r.Bottom;y++)for(int x=r.Left;x<r.Right;x++)mask.Append(f.Dark(x,y,110)?'1':'0');t.ProbeMask=mask.ToString();var area=Rect(t.ValueRect);int[] labels;var parts=Segment(f,area,out labels);var digits=new List<GlyphPart>();int separators;if(!TrySplitAmount(parts,digits,out separators)||digits.Count!=1)throw new Exception("报价训练图必须显示单个数字4");string glyph=Normalize(digits[0],labels,area.Width);if(!t.Glyphs.Any(g=>g.Digit==4&&g.Mask==glyph))t.Glyphs.Add(new GlyphTemplate{Digit=4,Mask=glyph});}
            }t.Validate();File.WriteAllText(Path.Combine(root,"data/bid-input.json"),Settings.Json.Serialize(t),Encoding.UTF8);
        }
    }
}
