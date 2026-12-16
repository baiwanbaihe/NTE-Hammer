using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Hammer {
    public class Settings {
        // BaseBid remains the medium tier so old configuration and INI files still work.
        public long BaseBid = 400000;
        public long? BaseBidLow, BaseBidHigh;
        public long BidFor(LotSize size){
            return size==LotSize.Low?(BaseBidLow??BaseBid):(size==LotSize.High?(BaseBidHigh??BaseBid):BaseBid);
        }
        public double[] Raises = {5,5,5,5};
        public double[] PricesWan = {70,70,233,500,1100,1680};
        public double[] Percents = {133,110,88,60,36,25};
        public string Instruments = "0";
        public long HeartBonus = 100000, SellBelow = 0;
        public bool SellLowRed = false, SellMidRed = false, SaveScreenshots = false;
        public bool SaveWonScreenshot = true, SaveHighValueScreenshot = true, SaveFruitScreenshot = true;
        public string ScreenshotDir = "";
        public bool ManualTakeover = false, LegacyPricing = true;
        public int ExitMode = 0;
        public string WindowTitle = "异环";
        public int PollMs = 250, MaxSessions = 0;
        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        public static Settings Load(string path,bool modelControlled=true) {
            if (!File.Exists(path)) return new Settings();
            if (!modelControlled) return Parse(File.ReadAllText(path, Encoding.UTF8), false);
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch (IOException) { return BackupOrDefaults(path); }
            catch (UnauthorizedAccessException) { return BackupOrDefaults(path); }
            try { return Parse(text, true); }
            catch (Exception) {
                // Preserve the exact invalid bytes, without replacing the known-good .bak.
                var recovered = BackupOrDefaults(path);
                string corrupt = path + ".corrupt";
                if (File.Exists(corrupt)) corrupt = path + "." + Guid.NewGuid().ToString("N") + ".corrupt";
                try { PreferencesStore.Write(path, Json.Serialize(recovered), corrupt); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return recovered;
            }
        }
        static Settings BackupOrDefaults(string path) {
            try { return Parse(File.ReadAllText(path + ".bak", Encoding.UTF8), true); }
            catch (Exception) { return new Settings(); }
        }
        static Settings Parse(string text, bool modelControlled) {
            var s = Json.Deserialize<Settings>(text);
            if (s == null) throw new Exception("配置为空");
            if (modelControlled) s.UseModelDefaults();
            s.Validate(modelControlled); return s;
        }
        internal void UseModelDefaults() {
            PollMs=250;
            SellLowRed=SellMidRed=ManualTakeover=false;
            ExitMode=0;
            if (ScreenshotDir == null) ScreenshotDir = "";
        }
        public string ResolveScreenshotDir(string runtimeRoot = null) {
            string custom = ScreenshotDir == null ? "" : ScreenshotDir.Trim();
            return string.IsNullOrEmpty(custom) ? AppPaths.DefaultScreenshotDir(runtimeRoot) : Path.GetFullPath(custom);
        }
        public void Save(string path) {
            Validate();
            PreferencesStore.Write(path, Json.Serialize(this));
        }
        public void Validate(bool modelControlled=true) {
            if(!modelControlled) {
                if (BaseBid < 0 || BaseBid > 999999999 || BaseBidLow < 0 || BaseBidLow > 999999999 || BaseBidHigh < 0 || BaseBidHigh > 999999999 || HeartBonus < 0 || HeartBonus > 999999999)
                    throw new Exception("金额须在有效范围内，预设价最高 999999999");
                if (Raises == null || Raises.Length != 4 || PricesWan == null || PricesWan.Length != 6 || Percents == null || Percents.Length != 6)
                    throw new Exception("需要四个加价率、六个价格和六个比例");
                foreach (double d in Raises.Concat(PricesWan).Concat(Percents))
                    if (double.IsNaN(d) || double.IsInfinity(d) || d < 0 || d > 100000) throw new Exception("比例或价格无效");
                var bounds = LegacyPricing ? new[]{PricesWan[0],PricesWan[2],PricesWan[3],PricesWan[4],PricesWan[5]} : PricesWan.Take(5).ToArray();
                for (int i=1;i<bounds.Length;i++) if(bounds[i]<bounds[i-1]) throw new Exception("分档价格须按升序排列");
            }
            if(SellBelow<0||SellBelow>999999999)throw new Exception("整仓出售门槛超出范围");
            if (Instruments == null || (Instruments != "" && Instruments != "0" &&
                (Instruments.Length>5 || Instruments.Any(c=>c<'1'||c>'5') || Instruments.Distinct().Count()!=Instruments.Length)))
                throw new Exception("仪器顺序用不重复的 1–5，例如 4、14；0 表示不用");
            if ((!modelControlled&&(ExitMode<0 || ExitMode>13)) || PollMs<100 || PollMs>5000 || MaxSessions<0 || string.IsNullOrWhiteSpace(WindowTitle))
                throw new Exception("退出方式、轮询间隔、局数或窗口标题无效");
            if (!string.IsNullOrWhiteSpace(ScreenshotDir)) {
                string dir = ScreenshotDir.Trim();
                if (dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(dir))
                    throw new Exception("截图存储目录必须为有效的绝对路径");
                try { Path.GetFullPath(dir); }
                catch (Exception) { throw new Exception("截图存储目录路径无效"); }
            }
        }
        // 只读取猫薄荷 INI，永不写回 C:\异环。
        public static Settings ImportIni(string path, Settings original) {
            var s = Json.Deserialize<Settings>(Json.Serialize(original));
            var map = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            byte[] bytes=File.ReadAllBytes(path);string contents;
            try{contents=new UTF8Encoding(false,true).GetString(bytes);}catch(DecoderFallbackException){contents=Encoding.GetEncoding(936).GetString(bytes);}
            foreach(var line in contents.TrimStart('\uFEFF').Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)) {
                int p=line.IndexOf('='); if(p>0) map[line.Substring(0,p).Trim()]=line.Substring(p+1).Trim();
            }
            Func<string,double,double> num=(k,d)=>map.ContainsKey(k)?double.Parse(map[k],System.Globalization.CultureInfo.InvariantCulture):d;
            s.BaseBid=(long)num("InputBox2",s.BaseBid); s.HeartBonus=(long)num("InputBox14",s.HeartBonus);
            s.SellBelow=(long)num("InputBox13",s.SellBelow);
            if(map.ContainsKey("InputBox15")) s.Instruments=map["InputBox15"];
            for(int i=0;i<4;i++) s.Raises[i]=num("Input加价"+(i+1),s.Raises[i]);
            for(int i=0;i<6;i++) {s.PricesWan[i]=num("Input价格"+(i+1),s.PricesWan[i]);s.Percents[i]=num("Input百分"+(i+1),s.Percents[i]);}
            s.SellLowRed=num("CheckBox60",s.SellLowRed?1:0)==1;
            s.SellMidRed=num("CheckBox65",s.SellMidRed?1:0)==1;
            s.SaveScreenshots=num("CheckBox59",s.SaveScreenshots?1:0)==1;
            s.ManualTakeover=num("CheckBox69",s.ManualTakeover?1:0)==1;
            s.ExitMode=(int)num("ComboBox12",s.ExitMode); s.Validate(false); return s;
        }
    }
    public static class Pricing {
        // @43310–43358：兼容版原本就跳过 Input价格2，末档恰等于阈值时为 666。
        public static long FromEstimate(Settings s,long estimate) {
            int bucket=5;
            if(s.LegacyPricing) {
                double[] b={s.PricesWan[0],s.PricesWan[2],s.PricesWan[3],s.PricesWan[4],s.PricesWan[5]};
                for(int i=0;i<b.Length;i++) if(estimate<b[i]*10000) {bucket=i;break;}
                if(estimate==b[4]*10000) return 666;
            } else {
                for(int i=0;i<5;i++) if(estimate<s.PricesWan[i]*10000) {bucket=i;break;}
            }
            return (long)Math.Floor(estimate*s.Percents[bucket]/100.0);
        }
        public static long BaseForRound(Settings s,int round,long estimate,double previous) {
            long bid=(long)Math.Max(previous==0?s.BaseBid:previous,FromEstimate(s,estimate));
            if(s.ExitMode>10 && round==s.ExitMode-9) bid=FromEstimate(s,estimate);
            return bid;
        }
        public static double AfterRound(Settings s,int round,long submitted,bool boosted) {
            if(round<1 || round>4) return submitted;
            return submitted*(1+s.Raises[round-1]/100.0*(boosted?2:1));
        }
        public static int InstrumentPosition(string order,int round) {
            if(string.IsNullOrEmpty(order)||order=="0"||round>order.Length) return -1;
            return InstrumentPosition(order,round,order.Substring(0,round-1));
        }
        public static int InstrumentPosition(string order,int round,string consumed) {
            if(string.IsNullOrEmpty(order)||order=="0"||round>order.Length)return -1;
            var remaining="12345";foreach(char used in consumed)remaining=remaining.Replace(used.ToString(),"");
            return remaining.IndexOf(order[round-1]);
        }
    }
}
