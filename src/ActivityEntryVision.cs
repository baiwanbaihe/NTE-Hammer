using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
namespace Hammer {
    public sealed class ActivityEntryTemplate {
        public int Width,Height,DarkThreshold=110;public int[] Region,ClickOffset;
        public string Mask,Source;public double MinScore=0.93;
        public void Validate(){if(Width<20||Height<10||Width>300||Height>100||Mask==null||Mask.Length!=Width*Height||Region==null||Region.Length!=4||ClickOffset==null||ClickOffset.Length!=2||MinScore<0.85||MinScore>1)throw new Exception("活动入口文字模板不完整");foreach(char c in Mask)if(c!='0'&&c!='1')throw new Exception("活动入口文字模板格式错误");}
        public static ActivityEntryTemplate Load(string root){var t=Settings.Json.Deserialize<ActivityEntryTemplate>(EmbeddedAssets.ReadText(root,"data/activity-entry.json","Hammer.Assets.activity-entry.json"));t.Validate();return t;}
    }
    public static class ActivityEntryVision {
        // 识别整行文字轮廓，避免原封面颜色特征受到画面/高亮/活动徽章变化的影响。
        public static Point? Find(PixelFrame frame,ActivityEntryTemplate t,out double bestScore) {
            bestScore=0;if(t==null)return null;
            var positives=new List<int>();var negatives=new List<int>();
            for(int i=0;i<t.Mask.Length;i++)if(t.Mask[i]=='1')positives.Add(i);else negatives.Add(i);
            var anchors=new List<int>();for(int i=0;i<16&&i<positives.Count;i++)anchors.Add(positives[i*positives.Count/16]);
            for(int i=0;i<8&&i<negatives.Count;i++)anchors.Add(negatives[i*negatives.Count/8]);
            int x1=Math.Max(0,t.Region[0]),y1=Math.Max(0,t.Region[1]);
            int x2=Math.Min(frame.Bitmap.Width-t.Width,t.Region[2]-t.Width),y2=Math.Min(frame.Bitmap.Height-t.Height,t.Region[3]-t.Height);
            int allowed=(int)Math.Floor(t.Mask.Length*(1-t.MinScore));Point? best=null;
            for(int y=y1;y<=y2;y++)for(int x=x1;x<=x2;x++) {
                var click=new Point(x+t.ClickOffset[0],y+t.ClickOffset[1]);
                if(click.X<280||click.X>1600||click.Y<250||click.Y>920)continue;
                int wrong=0;foreach(int a in anchors){if(frame.Dark(x+a%t.Width,y+a/t.Width,t.DarkThreshold)!=(t.Mask[a]=='1'))wrong++;if(wrong>2)break;}if(wrong>2)continue;
                wrong=0;for(int a=0;a<t.Mask.Length;a++){if(frame.Dark(x+a%t.Width,y+a/t.Width,t.DarkThreshold)!=(t.Mask[a]=='1'))wrong++;if(wrong>allowed)break;}
                if(wrong>allowed)continue;double score=1.0-wrong/(double)t.Mask.Length;
                if(score>bestScore){bestScore=score;best=click;if(score>0.995)return best;}
            }return best;
        }
        public static ActivityEntryTemplate Train(Bitmap source) {
            var rect=new Rectangle(588,860,120,31);var mask=new StringBuilder();
            for(int y=rect.Top;y<rect.Bottom;y++)for(int x=rect.Left;x<rect.Right;x++){var c=source.GetPixel(x,y);mask.Append(c.R<110&&c.G<110&&c.B<110?'1':'0');}
            var t=new ActivityEntryTemplate{Width=rect.Width,Height=rect.Height,Mask=mask.ToString(),Region=new[]{280,250,1650,940},ClickOffset=new[]{-80,-90},Source="tests/fixtures/urban_list_20261115.png; label rectangle 588,860,120,31; source game screenshot, offline training"};t.Validate();return t;
        }
    }
}
