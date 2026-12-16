using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
namespace Hammer {
    public class TailRule {
        public string Pattern;
        public int Weight;
    }
    public class TailLibrary {
        public int Unit=10000;
        public List<TailRule> Rules=new List<TailRule> {
            new TailRule{Pattern="0000",Weight=1},
            new TailRule{Pattern="0520",Weight=1},
            new TailRule{Pattern="{d}{d}{d}{d}",Weight=2}
        };
        public static TailLibrary Load(string path) {
            var result=Settings.Json.Deserialize<TailLibrary>(File.Exists(path)?File.ReadAllText(path,Encoding.UTF8):EmbeddedAssets.ReadText(null,null,"Hammer.Assets.tails.json"));
            if(result==null)throw new Exception("随机尾数库为空");result.Validate();return result;
        }
        public void Validate() {
            if(Unit!=10000)throw new Exception("当前版本报价粒度固定为万位（10000）");
            if(Rules==null||Rules.Count==0||Rules.Count>100)throw new Exception("随机尾数库需要 1–100 条规则");
            int total=0;
            foreach(var rule in Rules) {
                if(rule==null||rule.Weight<0||rule.Weight>10000)throw new Exception("尾数权重必须为 0–10000 的整数");
                for(int d=0;d<10;d++)Resolve(rule.Pattern,d);
                total+=rule.Weight;
            }
            if(total==0)throw new Exception("至少保留一条权重大于 0 的尾数");
        }
        public static int Resolve(string pattern,int digit) {
            if(string.IsNullOrWhiteSpace(pattern))throw new Exception("尾数不能为空");
            string expanded=pattern.Trim().Replace("{d}",digit.ToString(CultureInfo.InvariantCulture));
            if(expanded.Length<1||expanded.Length>4||expanded.Any(c=>c<'0'||c>'9'))throw new Exception("尾数填写 0–9999，或用 {d} 表示万位数字");
            return int.Parse(expanded,CultureInfo.InvariantCulture);
        }
        public long Generate(long bid,Random random,out long basis,out string selected) {
            // 正数向下取万位，例：666666 -> 660000；尾数独立选择。
            basis=(bid/Unit)*Unit;
            int ticket=random.Next(Rules.Sum(r=>r.Weight));
            foreach(var rule in Rules) {
                if(ticket<rule.Weight){selected=rule.Pattern;return basis+Resolve(rule.Pattern,(int)((basis/Unit)%10));}
                ticket-=rule.Weight;
            }
            throw new Exception("随机尾数权重异常");
        }
    }
    public class RuntimePreferences {
        public Settings Config;
        public TailLibrary Tails;
    }
    public sealed class PreferencesStore {
        readonly object gate=new object();readonly string configPath,tailPath;readonly bool modelControlled;
        RuntimePreferences current;
        public PreferencesStore(string root,bool modelControlled=true) {
            this.modelControlled=modelControlled;
            configPath=Path.Combine(root,"config.json");tailPath=Path.Combine(root,"data/随机尾数.json");
            current=new RuntimePreferences{Config=Settings.Load(configPath,modelControlled),Tails=modelControlled?null:TailLibrary.Load(tailPath)};
        }
        static T Clone<T>(T value){var json=new System.Web.Script.Serialization.JavaScriptSerializer();return json.Deserialize<T>(json.Serialize(value));}
        public RuntimePreferences Snapshot(){lock(gate)return Clone(current);}
        public bool Update(Settings config,TailLibrary tails=null) {
            config.Validate(modelControlled);
            if(modelControlled){config=Clone(config);config.UseModelDefaults();}
            else tails.Validate();
            lock(gate) {
                string a=Settings.Json.Serialize(config);
                if(modelControlled){
                    bool configChanged=!File.Exists(configPath)||File.ReadAllText(configPath,Encoding.UTF8)!=a;
                    if(configChanged)Write(configPath,a);
                    current=Clone(new RuntimePreferences{Config=config,Tails=null});
                    return configChanged;
                }
                string b=Settings.Json.Serialize(tails);
                bool changed=!File.Exists(configPath)||!File.Exists(tailPath)||File.ReadAllText(configPath,Encoding.UTF8)!=a||File.ReadAllText(tailPath,Encoding.UTF8)!=b;
                if(!File.Exists(configPath)||File.ReadAllText(configPath,Encoding.UTF8)!=a)Write(configPath,a);
                if(!File.Exists(tailPath)||File.ReadAllText(tailPath,Encoding.UTF8)!=b)Write(tailPath,b);
                current=Clone(new RuntimePreferences{Config=config,Tails=tails});
                if(changed) {
                    var preview=new List<object>();
                    foreach(long estimate in new long[]{100000,400000,700000,1000000,2330000,5000000,11000000,16800000}) {
                        long bid=Pricing.BaseForRound(config,1,estimate,0),basis=bid/10000*10000;
                        preview.Add(new{Estimate=estimate,FormulaBid=bid,Basis=basis,Candidates=tails.Rules.Where(r=>r.Weight>0).Select(r=>new{Rule=r.Pattern,Weight=r.Weight,Bid=basis+TailLibrary.Resolve(r.Pattern,(int)(basis/10000%10))}).ToArray()});
                    }
                    Write(Path.Combine(Path.GetDirectoryName(configPath),"logs/报价试算.json"),Settings.Json.Serialize(preview));
                }
                return changed;
            }
        }
        internal static void Write(string path,string content,string backup=null) {
            path=Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(temp,content,new UTF8Encoding(false));
                if(File.Exists(path))File.Replace(temp,path,backup??path+".bak");
                else File.Move(temp,path);
            } finally { if(File.Exists(temp))File.Delete(temp); }
        }
    }
}
