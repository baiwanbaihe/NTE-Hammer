using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Net;
using System.Net.Sockets;
using System.IO.Compression;
namespace Hammer {
    static class SelfTests {
        static int count;static readonly List<string> output=new List<string>();
        static void Check(bool condition,string name){if(!condition)throw new Exception("FAIL: "+name);count++;output.Add("PASS "+name);}
        static void Reject(Action action,string name){bool rejected=false;try{action();}catch{rejected=true;}Check(rejected,name);}
        public static int Run(string root) {
            try {
                RunLog.Initialize(Path.Combine(root,"tests/output/self-test-logs"));
                var empty=AppPaths.ResolveRuntimeRoot(Path.Combine(root,"tests",Guid.NewGuid().ToString("N")));
                var resources=typeof(SelfTests).Assembly.GetManifestResourceNames();
#if NATIVE_CORE
                Check(resources.Contains("Hammer.Assets.core.bin"),"embedded native x64 core.bin");
                for(int ai=0;ai<7;ai++)Check(resources.Contains("Hammer.Assets.a"+ai+".enc"),"embedded encrypted asset a"+ai);
                Check(!resources.Contains("Hammer.Assets.bid-model-v2.json.gz"),"plaintext model json is absent from assembly resources");
                var bundled=BidModelV2.LoadDefault(empty);
                Check(!string.IsNullOrEmpty(bundled.Id)&&bundled.Policy=="capital_preserving","native x64 core initializes and serves model metadata");
#else
                foreach(var name in new[]{"activity-entry.json","bid-input.json","digits.json","finance-glyphs.json",
                    "glyphs.json","patterns.json","tails.json","bid-model-v2.json.gz"})
                    Check(resources.Contains("Hammer.Assets."+name),"embedded "+name);
                var bundled=BidModelV2.LoadDefault(empty);
                string modelJson=EmbeddedAssets.ReadGzipText(null,null,"Hammer.Assets.bid-model-v2.json.gz");
                Check(!modelJson.Contains("\"trained_auctions\"") && modelJson.Contains("\"examples\""),
                    "embedded inference model excludes trained_auctions history");
#endif
                var templates=new PatternLibrary(empty);
                Check(templates.Finance.Wallet.Count>0 && templates.BidInput.Glyphs.Count>0 && templates.ActivityEntry!=null
                    && TailLibrary.Load(Path.Combine(empty,"data/随机尾数.json")).Rules.Count>0
                    && Object.ReferenceEquals(bundled,BidModelV2.LoadDefault(null)) && !Directory.EnumerateFileSystemEntries(empty).Any(),
                    "model is cached and all templates load in an empty folder without extraction");
                Check(!typeof(SelfTests).Assembly.GetReferencedAssemblies().Any(a=>a.Name=="System.Net.Http"),"framework-only transport");
                var store=new PreferencesStore(empty);
                var defaults=store.Snapshot().Config;
                Check(defaults.Instruments=="0" && defaults.SellBelow==0 && defaults.MaxSessions==0 && !defaults.SaveScreenshots && defaults.SaveWonScreenshot && defaults.SaveHighValueScreenshot && defaults.SaveFruitScreenshot && defaults.ScreenshotDir=="" && defaults.WindowTitle=="异环",
                    "model distribution defaults are zeroed out with screenshot categories enabled");
                string defaultShots=defaults.ResolveScreenshotDir(empty);
                Check(!string.IsNullOrWhiteSpace(defaultShots) && Path.GetFileName(defaultShots)=="HammerShots" && !string.Equals(Path.GetFullPath(defaultShots).TrimEnd('\\'),@"C:\异环",StringComparison.OrdinalIgnoreCase),
                    "default screenshot folder uses short English directory and does not overlap with 2.37 path");
                defaults.SellMidRed=defaults.SaveScreenshots=true;defaults.PollMs=900;defaults.Raises=null;
                store.Update(defaults,new TailLibrary{Rules=null});
                var normalized=store.Snapshot().Config;
                Check(normalized.PollMs==250 && normalized.SaveScreenshots && !normalized.SellMidRed && store.Snapshot().Tails==null,
                    "removed settings stay disabled while settlement screenshots remain configurable");
                var lib=new PatternLibrary(root);Check(lib.Patterns.Count==77,"all 77 auction and refresh features load");
                int attempts=0,repairs=0;var recoveryMessages=new List<string>();
                Recovery.Run("transient",()=>{if(++attempts<2)throw new Exception("temporary");},()=>repairs++,ms=>{},recoveryMessages.Add);
                Check(attempts==2&&repairs==1&&recoveryMessages.Any(x=>x.Contains("恢复成功")),"transient errors repair and retry instead of stopping");
                attempts=0;repairs=0;Reject(()=>Recovery.Run("persistent",()=>{attempts++;throw new Exception("persistent");},()=>repairs++,ms=>{},x=>{}),"persistent error eventually stops");
                Check(attempts==3&&repairs==2,"exactly three consecutive failures trigger stop");
                attempts=0;Reject(()=>Recovery.Run("cancel",()=>{attempts++;throw new System.OperationCanceledException();},()=>repairs++,ms=>{},x=>{}),"cancellation escapes recovery immediately");
                Check(attempts==1,"F12 cancellation is never retried");
                attempts=0;Reject(()=>Recovery.Run("outer",()=>Recovery.Run("inner",()=>{attempts++;throw new Exception("nested");},null,ms=>{},x=>{}),null,ms=>{},x=>{}),"nested retry exhaustion propagates");
                Check(attempts==3,"nested recovery cannot multiply retry limits");
                Check(lib.ActivityEntry!=null,"editable auction activity-title template loads");
                using(var frame=new PixelFrame(new Bitmap(1920,1080,PixelFormat.Format32bppArgb))){double score;Check(!ActivityEntryVision.Find(frame,lib.ActivityEntry,out score).HasValue,"missing auction title produces no guessed click coordinate");}
                var s=new Settings();s.Validate();
                var scene=AuctionLogEntry.Parse("第 12 场开始；预设400000，仪器4");
                Check(scene!=null&&scene.Line=="第12场开始","auction log strips configuration from session start");
                Check(AuctionLogEntry.Parse("第12场,第3回合--12:00:00").Line=="第12场 · 第3回合","auction log displays session and round");
                Check(AuctionLogEntry.Parse("出价660520").Line.Contains("660,520"),"auction log displays actual bid");
                Check(AuctionLogEntry.Parse("实际价值1100000").Line.Contains("1,100,000")&&AuctionLogEntry.Parse("结算结果：未拍得")!=null,"auction log displays settlement value and outcome");
                Check(new[]{"参数已自动保存 {}","停止按键已启用：F12 键盘回调","当前估价800000","使用原序号第 4 件仪器","报价基准660000，随机尾数规则0520","下轮保留价720000","启动，预设400000","数字校验失败：diagnostic"}.All(x=>AuctionLogEntry.Parse(x)==null),"auction log hides every excluded category");
                var loss=AuctionLogEntry.Parse("本局盈利-500总盈利-1200");
                Check(loss!=null&&loss.Total==-1200&&loss.Line.Contains("-500"),"auction log preserves negative profit and cumulative loss");
                Check(Pricing.FromEstimate(s,100000)==133000,"low estimate ratio");
                Check(Pricing.FromEstimate(s,700000)==770000,"legacy 700k boundary");
                Check(Pricing.FromEstimate(s,2330000)==2050400,"legacy 2.33m boundary");
                Check(Pricing.FromEstimate(s,16800000)==666,"legacy exact top threshold");
                Check(Pricing.FromEstimate(s,16800001)==4200000,"legacy above top threshold");
                Check(Pricing.BaseForRound(s,1,100000,0)==400000,"preset floor");
                Check(Pricing.BaseForRound(s,2,100000,500000)==500000,"previous round floor");
                s.ExitMode=11;Check(Pricing.BaseForRound(s,2,100000,500000)==133000,"selected round may reset below preset");s.ExitMode=0;
                Check(Pricing.AfterRound(s,1,400000,false)==420000,"single raise");
                Check(Math.Abs(Pricing.AfterRound(s,1,400000,true)-440000)<0.001,"double raise for bonus or many items");
                Check(Pricing.AfterRound(s,5,400000,true)==400000,"no implicit fifth raise");
                var tails=new TailLibrary();long basis;string selected;
                Check(tails.Generate(666666,new TicketRandom(0),out basis,out selected)==660000&&basis==660000,"wan basis truncates downward");
                Check(tails.Generate(666666,new TicketRandom(1),out basis,out selected)==660520,"editable 0520 tail");
                Check(tails.Generate(666666,new TicketRandom(2),out basis,out selected)==666666&&tails.Generate(666666,new TicketRandom(3),out basis,out selected)==666666,"repeat digit rule has two tickets");
                var literal=new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="0818",Weight=1}}};literal.Validate();
                Check(literal.Generate(666666,new TicketRandom(0),out basis,out selected)==660818,"custom literal tail");
                Reject(()=>new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="10000",Weight=1}}}.Validate(),"five digit tail rejected");
                Reject(()=>new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="0520",Weight=0}}}.Validate(),"zero total weight rejected");
                Check(GlobalKeyListener.IsDown(0,0x100,0x7B)&&GlobalKeyListener.IsDown(0,0x104,0x7B),"F12 and system F12 decoded");
                Check(!GlobalKeyListener.IsDown(0,0x100,0x78)&&!GlobalKeyListener.IsDown(-1,0x100,0x7B)&&!GlobalKeyListener.IsDown(0,0x101,0x7B),"other keys and key-up ignored");
                Check(GlobalKeyListener.IsDown(0,0x100,0x79),"F10 and F12 share the global listener");
                var edges=new KeyEdges();Check(edges.Feed(0x79,true)&&!edges.Feed(0x79,true)&&!edges.Feed(0x79,false)&&edges.Feed(0x79,true),"hook and polling share press-edge deduplication");
                Check(edges.Feed(0x7B,true)&&!edges.Feed(0x7B,true)&&!edges.Feed(0x41,true),"stop is independent from start; unrelated keys ignored");
                var combo=new KeyEdges();bool consumed;
                Check(!combo.Feed(0x79,true,true,out consumed)&&!consumed
                    &&!combo.Feed(0x79,true,false,out consumed)&&!consumed
                    &&!combo.Feed(0x79,false,false,out consumed)&&!consumed,
                    "Ctrl+F10 down, repeat after Ctrl release and key-up are passed through without starting");
                Check(combo.Feed(0x79,true,false,out consumed)&&consumed
                    &&!combo.Feed(0x79,true,true,out consumed)&&consumed
                    &&!combo.Feed(0x79,false,false,out consumed)&&consumed
                    &&combo.Feed(0x7B,true,true,out consumed)&&consumed,
                    "a new unmodified F10 starts once, release stays paired and F12 remains a stop key");
                Check(Win32.InputSize==(IntPtr.Size==8?40:28),"SendInput native union size matches architecture");
                Check(Pricing.InstrumentPosition("14",1)==0&&Pricing.InstrumentPosition("14",2)==2,"14 means original slots with removal");
                Check(Pricing.InstrumentPosition("4",1)==3&&Pricing.InstrumentPosition("4",2)==-1,"single instrument only in first round");
                s.LegacyPricing=false;s.PricesWan=new double[]{70,100,233,500,1100,1680};
                Check(Pricing.FromEstimate(s,700000)==770000&&Pricing.FromEstimate(s,11000000)==2750000,"continuous tier boundaries");
                Reject(()=>{var invalid=new Settings{Instruments="44"};invalid.Validate();},"duplicate instrument rejected");
                Reject(()=>{var invalid=new Settings{PollMs=1};invalid.Validate();},"busy loop configuration rejected");
                Reject(()=>{var invalid=new Settings();invalid.Percents[0]=double.NaN;invalid.Validate(false);},"NaN rejected");
                string testDir=Path.Combine(root,"tests/output");Directory.CreateDirectory(testDir);
                string fixture=Path.Combine(testDir,"import.ini");
                File.WriteAllText(fixture,"[配置]\r\nInputBox2=666666\r\nInputBox15=14\r\nInput加价1=11\r\nInput百分3=88\r\nInput价格3=233\r\nCheckBox60=0\r\n",Encoding.GetEncoding(936));
                var imported=Settings.ImportIni(fixture,new Settings());
                Check(imported.BaseBid==666666&&imported.Instruments=="14"&&imported.Raises[0]==11&&!imported.SellLowRed,"GBK INI import");
                string path=Path.Combine(testDir,"config.json");imported.Save(path);Check(Settings.Load(path).BaseBid==666666,"configuration round trip");
                imported.BaseBid=400000;imported.Save(path);Check(Settings.Load(path).BaseBid==400000&&File.Exists(path+".bak"),"atomic configuration backup");
                CheckConfigRecovery(empty);
                CheckSettlementScreenshots(testDir);
                string uiRoot=AppPaths.ResolveRuntimeRoot(Path.Combine(testDir,"ui-"+Guid.NewGuid().ToString("N")));
                MainForm.RenderOnly=true;
                using(var form=new MainForm(uiRoot,true)) {
                    Check(form.CurrentSettingsRoute=="Main","settings views start on main page");
                    form.EditNumericForTest("SellBelow",660000);
                    form.EditNumericForTest("MaxSessions",3);
                    form.EditInstrumentsForTest("14");
                    form.EditSaveScreenshotsForTest(true);
                    string customShots=Path.Combine(uiRoot,"my-shots");
                    form.OpenSettingsHomeForTest();
                    Check(form.CurrentSettingsRoute=="SettingsHome","settings button navigates to settings category index");
                    form.OpenScreenshotSettingsForTest();
                    Check(form.CurrentSettingsRoute=="SettingsScreenshots","category index opens settlement screenshot sub-page");
                    form.EditScreenshotDirForTest(customShots);
                    form.EditScreenshotCategoriesForTest(true,false,true);
                    Check(string.Equals(form.VisibleScreenshotDir,Path.GetFullPath(customShots),StringComparison.OrdinalIgnoreCase),"settings sub-page displays updated screenshot directory");
                    form.NavigateBackForTest();
                    Check(form.CurrentSettingsRoute=="SettingsHome","back from level 2 returns to settings category index");
                    form.NavigateBackForTest();
                    Check(form.CurrentSettingsRoute=="Main","back from settings index returns to main view");
                    var saved=Settings.Load(Path.Combine(uiRoot,"config.json"));
                    Check(saved.SellBelow==660000 && saved.MaxSessions==3 && saved.Instruments=="14" && saved.SaveScreenshots
                        && saved.SaveWonScreenshot && !saved.SaveHighValueScreenshot && saved.SaveFruitScreenshot
                        && string.Equals(saved.ScreenshotDir,Path.GetFullPath(customShots),StringComparison.OrdinalIgnoreCase),
                        "all model settings including screenshot category toggles and custom folder save immediately");
                    Check(Descendants(form).Count(c=>c.Text.Contains("目前仅适配真珠场，根据估价动态调整出价"))==1,
                        "applicability scope hint appears only on the home page");
                    Check(Descendants(form).OfType<SettingsNavRow>().Count()==1,"settings category directory is ready for expansion");
                    Check(!Directory.Exists(Path.Combine(uiRoot,"data")) && !saved.SellLowRed && !saved.SellMidRed
                        && saved.PollMs==250,"model UI maintains fixed distribution defaults");
                    var cards=Descendants(form).Where(c=>c is SurfaceCard || c is InfoPanel).ToArray();
                    var getStyle=typeof(System.Windows.Forms.Control).GetMethod("GetStyle",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                    Check(cards.Length>=3 && cards.All(c=>(bool)getStyle.Invoke(c,new object[]{System.Windows.Forms.ControlStyles.ResizeRedraw})),
                        "SurfaceCard and InfoPanel enable ResizeRedraw to prevent border drag rendering trails");
                    foreach(var message in new[]{"参数已自动保存 {}","当前估价800000","使用原序号第 4 件仪器","停止按键已启用：F12","第2场,第3回合--12:00:00","出价660520","实际价值1100000","结算结果：拍得","本局盈利379480总盈利379480"})form.PresentLogForTest(message);
                    Check(form.VisibleAuctionLog.Contains("第2场 · 第3回合")&&form.VisibleAuctionLog.Contains("660,520")&&form.VisibleAuctionLog.Contains("结算结果：拍得"),"auction view receives only business data");
                    Check(!form.VisibleAuctionLog.Contains("估价")&&!form.VisibleAuctionLog.Contains("仪器")&&!form.VisibleAuctionLog.Contains("F12")&&!form.VisibleAuctionLog.Contains("参数"),"auction view never exposes configuration or diagnostics");
                    Check(form.VisibleTotalProfit==379480,"sticky cumulative profit updates at settlement");
                    form.PresentLogForTest("本局盈利-500总盈利378980");Check(form.VisibleTotalProfit==378980,"sticky profit deducts losing settlements");
                    form.PresentLogForTest("净盈亏累计348980 部分");
                    form.PresentLogForTest("本局盈利1000总盈利379980");
                    Check(form.VisibleTotalProfit==348980&&!form.VisibleAuctionLog.Contains("部分"),
                        "net updates stay in the summary and are not overwritten by old gross settlement events");
                    for(int i=0;i<320;i++)form.PresentLogForTest("出价660520");
                    Check(form.VisibleAuctionLog.Contains("第2场 · 第3回合")
                        &&form.VisibleAuctionLog.Split(new[]{"\r\n","\n"},StringSplitOptions.RemoveEmptyEntries).Length>320,
                        "old auction log entries survive the former 300-line boundary");
                    Check(form.VisibleStatus=="一切正常","footer stays normal for ordinary updates");
                    form.PresentLogForTest("步骤异常：报价校验等待");
                    form.ChangeActivityForTest("已停止");
                    form.ChangeActivityForTest("正在准备");
                    form.PresentLogForTest("步骤异常：正在重新识别");
                    Check(form.VisibleStatus.Contains("2")&&form.VisibleTotalProfit==348980
                        &&form.VisibleAuctionLog.Contains("第2场 · 第3回合"),
                        "footer faults, total and history survive stopping and restarting activity");
                    Check(!Descendants(form).Any(c=>c is System.Windows.Forms.TabControl),"all options share a single page");
                    var buttons=Descendants(form).OfType<System.Windows.Forms.Button>().Select(b=>b.Text).ToArray();
                    Check(buttons.Any(t=>t.Contains("开始")) && buttons.Any(t=>t.Contains("停止")) && buttons.Contains("更改目录") && buttons.Contains("打开目录") && buttons.Contains("恢复默认") && buttons.Contains("← 返回"),
                        "main and settings actions are present");
                    var gearButtons=Descendants(form).OfType<SettingsIconButton>().ToArray();
                    Check(gearButtons.Length==1 && string.IsNullOrEmpty(gearButtons[0].Text),
                        "top-right settings button renders icon only without text");
                    Check(!Descendants(form).Any(c=>c.Text.Contains("碧波")||c.Text.Contains("辣条")||c.Text.Contains("导入原配置")||c.Text.Contains("保存参数")),"removed UI options are absent");
                }
                foreach(string sample in new[]{"0","123456789","828045"}) {
                    var bmp=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(bmp))g.Clear(Color.Black);
                    for(int i=0;i<sample.Length;i++)foreach(var p in PixelFrame.Rules(lib.Digits[sample[i].ToString()]))
                        if(!p.Negative)bmp.SetPixel(1495+i*31+p.X,150+p.Y,Color.FromArgb(p.R,p.G,p.B));
                    using(var frame=new PixelFrame(bmp))Check(frame.ReadNumber(lib.Digits)==long.Parse(sample),"digit feature recognition "+sample);
                }
                using(var frame=new PixelFrame(new Bitmap(1920,1080,PixelFormat.Format32bppArgb)))Check(!frame.ReadNumber(lib.Digits).HasValue,"unreadable number is missing, not zero");
                Check(lib.Glyphs.Select(g=>g.Digit).Distinct().Count()==10,"complete 0-9 glyph library");
                using(var frame=new PixelFrame(new Bitmap(1920,1080,PixelFormat.Format32bppArgb))){string detail;Check(!GlyphOcr.Read(frame,lib.Glyphs,out detail).HasValue,"blank frame rejected by glyph reader");}
                using(var frame=new PixelFrame(new Bitmap(1920,1080,PixelFormat.Format32bppArgb)))Check(!BidInputVision.Read(frame,lib.BidInput).Open,"absent keypad cannot be read as a cleared input");
                var stray=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(stray))g.Clear(Color.White);
                foreach(var p in PixelFrame.Rules(lib.Patterns["p42219"]))if(!p.Negative)stray.SetPixel(1247+p.X,444+p.Y,Color.FromArgb(p.R,p.G,p.B));
                using(var frame=new PixelFrame(stray)){double score;Check(frame.Find(lib.Patterns["p42219"]).HasValue&&!ActivityEntryVision.Find(frame,lib.ActivityEntry,out score).HasValue,"legacy false-positive image colors cannot identify an activity card without its title");}
                var fixedTails=new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="0520",Weight=1}}};
                CheckBidReadbackDelay();
                CheckContinuousRecovery(root);
                var exactPad=new FakeGame{Estimate=27376,MisleadingColors=true};var exactEngine=new AuctionEngine(new Settings{Instruments="0"},exactPad,x=>{},null,fixedTails);exactEngine.ProcessRound();
                Check(exactEngine.LastBid==400520&&string.Concat(exactPad.Pad.Entered)=="400520"&&exactPad.Pad.Clears==1&&exactPad.Pad.Confirmed.SequenceEqual(new long[]{400520}),"clear then all six digits then both confirmation steps submit 400520 despite misleading colors");
                foreach(long amount in new[]{123456789L,102304567L}) {
                    var keypad=new FakeGame{Estimate=1};var rules=new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern=(amount%10000).ToString("D4"),Weight=1}}};
                    new AuctionEngine(new Settings{BaseBid=amount,Instruments="0"},keypad,x=>{},null,rules).ProcessRound();
                    Check(string.Concat(keypad.Pad.Entered)==amount.ToString()&&keypad.Pad.Confirmed.Single()==amount,"all keypad digits preserve complete nine-digit value "+amount);
                }
                var dropped=new FakeGame{Estimate=27376};dropped.Pad.DropDigit=0;var dropEngine=new AuctionEngine(new Settings{Instruments="4"},dropped,x=>{},null,fixedTails);dropEngine.ProcessRound();
                Check(dropped.Pad.Clears==2&&dropped.Pad.Confirmed.SequenceEqual(new long[]{400520})&&dropEngine.Round==1&&dropped.Clicks.Count(x=>x=="410,1006")==1,"a dropped zero triggers clear and same-quote retry without another instrument or round");
                var stuckClear=new FakeGame{Estimate=27376};stuckClear.Pad.IgnoreClear=true;
                Reject(()=>new AuctionEngine(new Settings{Instruments="0"},stuckClear,x=>{},null,fixedTails).ProcessRound(),"uncleared existing amount stops after three correction attempts");
                Check(stuckClear.Pad.Clears==3&&stuckClear.Pad.Entered.Count==0&&stuckClear.Pad.Confirms==0,"failed clear never appends digits to the old amount and never confirms");
                var vanished=new FakeGame{Estimate=27376};vanished.Pad.CloseAfterDigit=true;
                Reject(()=>new AuctionEngine(new Settings{Instruments="0"},vanished,x=>{},null,fixedTails).ProcessRound(),"closing keypad mid-input cannot proceed to confirmation");
                Check(vanished.Pad.Confirms==0,"unexpected screen changes never submit an incomplete amount");
                var io=new FakeGame();var messages=new List<string>();var cfg=new Settings{Instruments="4"};
                var engine=new AuctionEngine(cfg,io,messages.Add,null);engine.ProcessRound();
                Check(io.Clicks.Contains("400,700"),"original fourth instrument position");
                Check(engine.LastBid>=880000&&engine.LastBid<=889999,"estimate formula is submitted with wan tail");
                long previous=engine.LastBid;engine.ProcessRound();
                Check(engine.LastBid>=previous,"round carry is retained");Check(io.Clicks.Count(x=>x=="410,1006")==1,"no repeated instrument");
                var noOcr=new FakeGame{Estimate=null};Reject(()=>new AuctionEngine(new Settings{Instruments="0"},noOcr,messages.Add,null).ProcessRound(),"missing OCR stops the round");
                Check(noOcr.Submitted==0,"missing OCR sends no bid");
                var unstable=new FakeGame{Unstable=true};var recoveringRound=new AuctionEngine(new Settings{Instruments="0"},unstable,messages.Add,null);recoveringRound.ProcessRound();
                Check(unstable.Submitted==1&&recoveringRound.Round==1,"transient OCR inconsistency is corrected in the same round");
                var alwaysUnstable=new FakeGame{AlwaysUnstable=true};Reject(()=>new AuctionEngine(new Settings{Instruments="0"},alwaysUnstable,messages.Add,null).ProcessRound(),"persistently inconsistent OCR stops after recovery attempts");Check(alwaysUnstable.Submitted==0,"persistent inconsistency never submits a bid");
                var manual=new FakeGame{CursorMoved=true};new AuctionEngine(new Settings{Instruments="0",ManualTakeover=true},manual,messages.Add,null).ProcessRound();Check(manual.Submitted==0,"manual takeover stops automatic bids");
                var exitIo=new FakeGame{ExitReady=true};var exitEngine=new AuctionEngine(new Settings{Instruments="0",ExitMode=6},exitIo,messages.Add,null);exitEngine.ProcessRound();exitEngine.ProcessRound();
                Check(exitIo.Keys.Contains(27)&&exitIo.Clicks.Contains("1160,710")&&!exitIo.Clicks.Contains("69,984")&&!exitIo.Clicks.Contains("501,884")&&!exitIo.Clicks.Contains("147,553"),"withdraw returns by escape and skips the whole emote sequence");
                var dynamicConfig=new Settings{Instruments="4"};var dynamicIo=new FakeGame();
                var dynamicEngine=new AuctionEngine(dynamicConfig,dynamicIo,messages.Add,null,literal,()=>new RuntimePreferences{Config=dynamicConfig,Tails=literal});
                dynamicEngine.ProcessRound();dynamicConfig=new Settings{BaseBid=2000000,Instruments="12"};dynamicEngine.ProcessRound();
                Check(dynamicEngine.LastBid==2000818,"saved pricing changes apply next round");
                Check(dynamicIo.Clicks.Contains("400,440"),"live instrument edit respects already consumed original slots");
                
                var flow=new FullFlowGame();var flowEvents=new List<string>();
                var full=new AuctionEngine(new Settings{MaxSessions=2,Instruments="4"},flow,flowEvents.Add,null);full.Run();
                Check(full.Session==2&&flow.Submitted==10,"full replay navigates, matches and bids through five rounds in two sessions");
                Check(flow.MapKeys==1&&flow.StockOpens==2,"home start opens the map once and opens instruments only once per match");
                {
                    var extended=new FullFlowGame{RoundsBeforeSettlement=6,RoundSixBidVisible=true};
                    var extendedEvents=new List<string>();
                    var zeroTails=new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="0000",Weight=1}}};
                    var extendedEngine=new AuctionEngine(new Settings{MaxSessions=1,Instruments="4"},extended,extendedEvents.Add,null,zeroTails);
                    extendedEngine.Run();
                    Check(extended.Pad.Confirmed.SequenceEqual(new long[]{880000,920000,960000,1000000,1050000,1050000})
                        &&extended.Submitted==6&&extended.Settled==1&&extended.Instruments==1
                        &&extendedEvents.Count(x=>x.StartsWith("第1场,第6回合--"))==1
                        &&extendedEvents.Count(x=>x=="结算结果：拍得")==1,
                        "sixth-round replay confirms exactly once with the existing bid rules, then settles without another instrument or bid");
                }
                CheckDailyRefresh(root,lib);
                CheckTelemetry(root,lib);
                CheckModelPreview(root,lib);
                CheckModelControl(root);
                CheckModelRoundStrategy(root);
                CheckMarketModel(root);
                CheckFinance(root,lib);
                var lobby=new FullFlowGame("lobby",true);var lobbyEvents=new List<string>();
                new AuctionEngine(new Settings{MaxSessions=1,Instruments="4"},lobby,lobbyEvents.Add,null).Run();
                Check(lobby.MapKeys==0&&lobby.Matches==1&&lobby.Stocked==0&&lobby.StockOpens==1,"lobby start skips navigation and confirms already-full instruments without purchasing");
                Check(lobbyEvents.Any(x=>x.Contains("已识别竞拍大厅"))&&lobbyEvents.Any(x=>x.Contains("当前无需补充")),"lobby route and inventory status are explicit in backend log");
                foreach(string startPage in new[]{"map","entries"}) {
                    var mapped=new FullFlowGame(startPage);
                    new AuctionEngine(new Settings{MaxSessions=1,Instruments="0"},mapped,x=>{},null).Run();
                    Check(mapped.MapKeys==0&&mapped.Submitted==5,"startup resumes directly from "+startPage);
                }
                var noRecheck=new FullFlowGame("lobby"){StallStock=true};
                new AuctionEngine(new Settings{MaxSessions=1,Instruments="4"},noRecheck,x=>{},null).Run();
                Check(noRecheck.Stocked==1&&noRecheck.StockOpens==1&&noRecheck.Matches==1,"refill confirmation proceeds to match without reopening or rechecking the instrument page");
                var missingStock=new FullFlowGame("lobby"){MissingStock=true};
                Reject(()=>new AuctionEngine(new Settings{MaxSessions=1,Instruments="4"},missingStock,x=>{},null).Run(),"failed stock-panel click is not treated as full inventory");
                Check(missingStock.Matches==0&&missingStock.StockOpens==3,"failed stock-page opening is corrected twice then stopped after three attempts");
                Check(flow.Stocked==2&&flow.Instruments==2,"full replay replenishes and uses the original fourth instrument in each session");
                Check(flow.Sold==0&&flow.Settled==2,"new defaults settle without individual red item sales");
                Check(flowEvents.Count(x=>x.StartsWith("出价"))==10&&flowEvents.Count(x=>x=="结算结果：拍得")==2,"full replay publishes only confirmed bids and settlement results");
                CheckSettlementWarehouse();
                var gradual=new FullFlowGame("entries"){EntryAppearsAfterWheels=3};
                new AuctionEngine(new Settings{MaxSessions=1,Instruments="0"},gradual,x=>{},null).Run();
                Check(gradual.EntryWheels==9&&gradual.EntryWheelAmounts.Take(9).All(n=>n==-6)&&gradual.EntryClicks==1&&gradual.EarlyEntryProbes==0,"original nine downward scrolls complete before any entry lookup or click");
                var clickCorrection=new FullFlowGame("entries"){EntryClickFailures=1};
                new AuctionEngine(new Settings{MaxSessions=1,Instruments="0"},clickCorrection,x=>{},null).Run();
                Check(clickCorrection.EntryClicks==2&&clickCorrection.Matches==1,"unresponsive activity-card click is relocated and retried");
                var absentEntry=new FullFlowGame("entries"){NoEntry=true};
                Reject(()=>new AuctionEngine(new Settings{MaxSessions=1,Instruments="0"},absentEntry,x=>{},null).Run(),"missing entry stops only after bounded corrective scans");
                Check(absentEntry.EntryClicks==0&&absentEntry.EntryWheelAmounts.Count(n=>n==8)==2,"missing entry corrects scrolling twice and never clicks a guessed position");
                var recoverOcr=new FullFlowGame("lobby"){BadEstimateReads=1};var ocrEvents=new List<string>();
                new AuctionEngine(new Settings{MaxSessions=1,Instruments="4"},recoverOcr,ocrEvents.Add,null).Run();
                Check(recoverOcr.Instruments==1&&recoverOcr.Submitted==5&&ocrEvents.Count(x=>x.StartsWith("第1场,第1回合--"))==1,"OCR recovery preserves round number and never consumes the instrument again");
                var recoverSettlement=new FullFlowGame("lobby"){SettleReadFailures=1,SettlementCloseFailures=1};var settleEvents=new List<string>();
                string settleCsv=Path.Combine(testDir,"recovery_settlement_"+Guid.NewGuid().ToString("N")+".csv");
                new AuctionEngine(new Settings{MaxSessions=1,Instruments="0"},recoverSettlement,settleEvents.Add,settleCsv).Run();
                Check(recoverSettlement.Settled==1&&settleEvents.Count(x=>x.StartsWith("本局盈利"))==1&&File.ReadAllLines(settleCsv).Length==2,"settlement read and close recovery never reopens results or counts profit and CSV twice");
                var recoverSale=new FullFlowGame("lobby"){SellFailures=1};
                new AuctionEngine(new Settings{MaxSessions=2,Instruments="0",SellLowRed=true},recoverSale,x=>{},null).Run();
                Check(recoverSale.Sold==1&&recoverSale.Matches==2,"inventory sale errors return to the lobby and finish selling before another match");
                string blockedParent=Path.Combine(testDir,"blocked_record_"+Guid.NewGuid().ToString("N"));File.WriteAllText(blockedParent,"fixture");
                var recordIo=new FullFlowGame("lobby");var recordEvents=new List<string>();var recordEngine=new AuctionEngine(new Settings{MaxSessions=1,Instruments="0"},recordIo,recordEvents.Add,Path.Combine(blockedParent,"sessions.csv"));
                Reject(()=>recordEngine.Run(),"persistent settlement-file failure stops after recovery");
                Check(recordEvents.Count(x=>x.StartsWith("本局盈利"))==1&&recordEngine.TotalSpread==1500000-recordEngine.LastBid,"retrying failed CSV storage cannot add profit more than once");
                var blockedMatch=new FullFlowGame{StallMatch=true};var blockedEvents=new List<string>();
                Reject(()=>new AuctionEngine(new Settings{Instruments="0",MaxSessions=1},blockedMatch,blockedEvents.Add,null).Run(),"unresponsive match button stops rather than looping silently");
                Check(blockedMatch.Submitted==0&&blockedMatch.Checkpoints.Contains("匹配未响应")&&blockedMatch.MatchClicks==3,"failed matching repairs and retries three times, with diagnostics and no bid");
                var blockedBid=new FullFlowGame{StallBid=true};var bidEvents=new List<string>();
                Reject(()=>new AuctionEngine(new Settings{Instruments="0",MaxSessions=1},blockedBid,bidEvents.Add,null).Run(),"unconfirmed bid stops on unchanged button");
                Check(!bidEvents.Any(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"^出价\d+$"))&&blockedBid.Checkpoints.Contains("报价未响应"),"failed bid is never logged as actual successful bid");
                var replay=new FakeGame{Replay=true};var events=new List<string>();
                string csv=Path.Combine(testDir,"sessions_"+Guid.NewGuid().ToString("N")+".csv");
                var run=new AuctionEngine(new Settings{MaxSessions=1,Instruments="0"},replay,events.Add,csv);run.Run();
                Check(run.Session==1&&replay.Submitted==2,"two-round replay without duplicate bids");
                long finalBid=long.Parse(events.Last(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"^出价\d+$")).Substring(2));
                Check(run.TotalSpread==1500000-finalBid,"winning spread recorded");
                Check(File.ReadAllText(csv).Contains("拍得"),"structured settlement record");
                Check(events.Contains("结算结果：拍得"),"engine publishes explicit settlement outcome to the log view");
                Check(events.Any(x=>x.StartsWith("第1场,第1回合--"))&&events.Any(x=>x.StartsWith("当前估价800000"))&&events.Any(x=>x.StartsWith("本局盈利")),"original text log event syntax retained");
                File.WriteAllLines(Path.Combine(testDir,"replay_legacy_log.txt"),new[]{DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")}.Concat(events).Concat(new[]{"停止-独立版1.0"}),Encoding.UTF8);
                string logRoot=Path.Combine(testDir,"log-check");RunLog.Initialize(logRoot);RunLog.BeginRun();
                RunLog.Write("第1场,第1回合--12:00:00");RunLog.Write("出价666520");RunLog.Write("停止-独立版1.0");
                string written=File.ReadAllText(Path.Combine(logRoot,"logs/日志.txt"),Encoding.UTF8);
                Check(written.Contains("\n出价666520")&&written.Contains("停止-独立版1.0"),"original log lines flushed synchronously");
                Check(Directory.GetFiles(Path.Combine(logRoot,"logs"),"*.log").Length>0,"separate timestamped run log");
                using(var lockedLog=File.Open(Path.Combine(logRoot,"logs/日志.txt"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                using(var stopForm=new MainForm(uiRoot))
                using(var cancel=new CancellationTokenSource()) {
                    RunLog.BeginRun(new Settings());
                    RunLog.Write("locked log probe");
                    // Exercise the real stop handler on the hidden render-only form, without installing a hook.
                    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                    typeof(MainForm).GetField("cancel",flags).SetValue(stopForm,cancel);
                    var stopMessage=System.Windows.Forms.Message.Create(stopForm.Handle,GlobalKeyListener.StopMessage,IntPtr.Zero,IntPtr.Zero);
                    typeof(MainForm).GetMethod("WndProc",flags).Invoke(stopForm,new object[]{stopMessage});
                    Check(cancel.IsCancellationRequested && Directory.GetFiles(Path.Combine(logRoot,"logs"),"*.log")
                        .Any(f=>File.ReadAllText(f).Contains("全局 F12：停止")),
                        "locked shared log cannot throw during BeginRun or stop, per-run log still works");
                }
                RunLog.Initialize(root);
                output.Add("SUCCESS: "+count+" checks. No game inputs were sent.");
                File.WriteAllLines(Path.Combine(root,"logs/self-test.txt"),output,Encoding.UTF8);return 0;
            }catch(Exception ex){output.Add(ex.ToString());File.WriteAllLines(Path.Combine(root,"logs/self-test.txt"),output,Encoding.UTF8);return 1;}
        }
        static void CheckConfigRecovery(string root) {
            string folder=AppPaths.ResolveRuntimeRoot(Path.Combine(root,"recovery"));
            string path=Path.Combine(folder,"config.json");
            var good=new Settings { Instruments="14", MaxSessions=7, SellBelow=4321000 };
            good.Save(path);
            new Settings().Save(path);
            string backup=File.ReadAllText(path+".bak");
            File.WriteAllText(path,"{broken");
            var restored=new PreferencesStore(folder).Snapshot().Config;
            Check(restored.Instruments=="14" && restored.MaxSessions==7 && restored.SellBelow==4321000
                && File.ReadAllText(path+".corrupt")=="{broken" && File.ReadAllText(path+".bak")==backup
                && Settings.Load(path).MaxSessions==7,"corrupt configuration preserved and restored from valid .bak");
            File.WriteAllText(path+".bak","null");
            File.WriteAllText(path,"{\"MaxSessions\":-1}");
            var defaults=new PreferencesStore(folder).Snapshot().Config;
            Check(defaults.Instruments=="0" && defaults.SellBelow==0 && defaults.MaxSessions==0
                && Directory.GetFiles(folder,"*.corrupt").Length==2 && File.ReadAllText(path+".corrupt")=="{broken"
                && Settings.Load(path).MaxSessions==0,"invalid settings and invalid backup restore defaults without losing older corrupt files");
            File.Delete(path+".bak");
            File.WriteAllText(path,"");
            Check(Settings.Load(path).Instruments=="0" && Directory.GetFiles(folder,"*.corrupt").Length==3,
                "empty configuration without a backup recovers on startup");

            string existingPath=Path.Combine(folder,"existing.json");
            File.WriteAllText(existingPath,"{\"Instruments\":\"42\",\"SellBelow\":11000000,\"MaxSessions\":0}");
            var kept=Settings.Load(existingPath,true);
            Check(kept.Instruments=="42" && kept.SellBelow==11000000,
                "existing user configuration is preserved across upgrades");
        }
        static void CheckSettlementScreenshots(string testDir) {
            string shotDir=Path.Combine(testDir,"shot-names-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(shotDir);
            var ts=new DateTime(2026,12,16,14,30,5);
            string first=NativeGame.NextScreenshotPath(shotDir,"hammer_win",ts);
            Check(Path.GetFileName(first)=="hammer_win_20261216_143005.jpg","custom ASCII JPG screenshot naming");
            File.WriteAllBytes(first,new byte[]{1});
            string second=NativeGame.NextScreenshotPath(shotDir,"hammer_win",ts);
            Check(Path.GetFileName(second)=="hammer_win_20261216_143005_1.jpg","same-second screenshots do not overwrite");

            var wonNormal=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=4200000,SettlementAnimationFrames=2};
            var wonNormalSettings=new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=true,SellBelow=0};
            new AuctionEngine(wonNormalSettings,wonNormal,x=>{},null).Run();
            Check(wonNormal.Snapshots.SequenceEqual(new[]{"hammer_win"}) && wonNormal.AnimationChecks==3,
                "normal won settlement waits for p42923 animation before capturing hammer_win");

            var highLost=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=12000000,LoseAuction=true,SettlementAnimationFrames=1};
            var highLostSettings=new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=true};
            new AuctionEngine(highLostSettings,highLost,x=>{},null).Run();
            Check(highLost.Snapshots.SequenceEqual(new[]{"hammer_10m"}) && highLost.AnimationChecks==2,
                "ten-million settlement waits for p42886 animation and captures hammer_10m even when not won");

            var disabled=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=12000000};
            new AuctionEngine(new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=false},disabled,x=>{},null).Run();
            Check(disabled.Snapshots.Count==0,"disabled settlement screenshot switch captures nothing");

            var onlyHigh=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=4200000};
            new AuctionEngine(new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=true,SaveWonScreenshot=false,SaveHighValueScreenshot=true,SaveFruitScreenshot=false},onlyHigh,x=>{},null).Run();
            Check(onlyHigh.Snapshots.Count==0,"disabling won screenshot skips sub-10m won settlement");

            var wonFallback=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=12000000};
            new AuctionEngine(new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=true,SaveWonScreenshot=true,SaveHighValueScreenshot=false,SaveFruitScreenshot=false},wonFallback,x=>{},null).Run();
            Check(wonFallback.Snapshots.SequenceEqual(new[]{"hammer_win"}),"disabling high-value screenshot still captures won settlement when won switch is on");

            var highLostOff=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=12000000,LoseAuction=true};
            new AuctionEngine(new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=true,SaveWonScreenshot=true,SaveHighValueScreenshot=false,SaveFruitScreenshot=false},highLostOff,x=>{},null).Run();
            Check(highLostOff.Snapshots.Count==0,"disabling high-value screenshot skips lost 10m settlement");

            var fruitOn=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=4200000,LoseAuction=true,MockFruitReward=1500000};
            new AuctionEngine(new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=true,SaveWonScreenshot=false,SaveHighValueScreenshot=false,SaveFruitScreenshot=true},fruitOn,x=>{},null).Run();
            Check(fruitOn.Snapshots.SequenceEqual(new[]{"hammer_bonus"}),"enabling fruit screenshot captures hammer_bonus when reward exceeds 1m");

            var fruitOff=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=4200000,LoseAuction=true,MockFruitReward=1500000};
            new AuctionEngine(new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=true,SaveWonScreenshot=false,SaveHighValueScreenshot=false,SaveFruitScreenshot=false},fruitOff,x=>{},null).Run();
            Check(fruitOff.Snapshots.Count==0,"disabling fruit screenshot skips hammer_bonus");

            var singleOnly=new FullFlowGame("lobby",false){RoundsBeforeSettlement=1,SettlementValue=12000000,LoseAuction=true,MockFruitReward=1500000};
            new AuctionEngine(new Settings{MaxSessions=1,Instruments="0",SaveScreenshots=true,SaveWonScreenshot=true,SaveHighValueScreenshot=true,SaveFruitScreenshot=true},singleOnly,x=>{},null).Run();
            Check(singleOnly.Snapshots.SequenceEqual(new[]{"hammer_10m"}),"settlement saves at most one screenshot even when both 10m and bonus match");

            var flicker=new RevealTracker();
            bool firstHit;
            Check(flicker.Scan(5,1,new long?[]{120000,null,null,null},out firstHit)==null && firstHit
                && flicker.Scan(5,1,new long?[]{null,null,null,null},out firstHit)==null
                && flicker.Scan(5,1,new long?[]{120000,null,null,null},out firstHit).SequenceEqual(new long?[]{120000,null,null,null}),
                "reveal tracker tolerates a single null flicker frame without losing the seat");
            var twoNulls=new RevealTracker();
            Check(twoNulls.Scan(5,2,new long?[]{120000,null,null,null},out firstHit)==null
                && twoNulls.Scan(5,2,new long?[]{null,null,null,null},out firstHit)==null
                && twoNulls.Scan(5,2,new long?[]{null,null,null,null},out firstHit)==null
                && twoNulls.Scan(5,2,new long?[]{120000,null,null,null},out firstHit)==null,
                "reveal tracker clears prior candidate after two consecutive missing frames");
            using(var seatBmp=new Bitmap(1920,1080,PixelFormat.Format32bppArgb)) {
                for(int x=153;x<164;x++)seatBmp.SetPixel(x,192+1*160,Color.FromArgb(220,120,40));
                using(var seatFrame=new PixelFrame(seatBmp,false))
                    Check(CompetitionCapture.ReadOwnSeat(seatFrame)==2,"zero-copy PixelFrame own-seat detection matches Bitmap detection");
            }
        }
        static string Inflate(Stream stream) {
            using(var gzip=new GZipStream(stream,CompressionMode.Decompress))
            using(var input=new StreamReader(gzip,Encoding.UTF8))return input.ReadToEnd();
        }
        static HttpListenerContext Receive(HttpListener server) {
            var result=server.BeginGetContext(null,null);
            using(var wait=result.AsyncWaitHandle)
                if(!wait.WaitOne(6000))throw new TimeoutException("未收到本地测试请求");
            return server.EndGetContext(result);
        }
        static void DrawAmount(Bitmap frame, int left, int top, string text, List<GlyphTemplate> glyphs) {
            foreach(char c in text) {
                if(c==',') {
                    for(int x=0;x<4;x++)for(int y=20;y<27;y++)frame.SetPixel(left+x,top+y,Color.White);
                    left+=9;
                    continue;
                }
                var glyph=glyphs.First(g=>g.Digit==c-'0');
                for(int y=0;y<24;y++)for(int x=0;x<16;x++)
                    if(glyph.Mask[y*16+x]=='1')frame.SetPixel(left+x,top+y,Color.White);
                left+=21;
            }
        }
        static void CheckTelemetry(string root,PatternLibrary library) {
            const string endpoint="HAMMER_TELEMETRY_ENDPOINT",token="HAMMER_TELEMETRY_TOKEN";
            string previousEndpoint=Environment.GetEnvironmentVariable(endpoint),previousToken=Environment.GetEnvironmentVariable(token);
            string isolated=AppPaths.ResolveRuntimeRoot(Path.Combine(root,"tests","telemetry-"+Guid.NewGuid().ToString("N")));
            string pending=Path.Combine(isolated,"telemetry/pending");
            Func<string[]> files=()=>Directory.GetFiles(pending,"*.json.gz");
            var debug=new List<string>();
            string install;
            try {
                Environment.SetEnvironmentVariable(endpoint,"https://REPLACE_WITH_YOUR_WORKER.workers.dev/v1/ingest");
                Environment.SetEnvironmentVariable(token,"test-loopback-only");
                using(var uploader=new TelemetryUploader(isolated,debug.Add)) {
                    install=uploader.InstallId;
                    Check(!uploader.IsConfigured,"placeholder endpoint disables all network activity");
                    var capture=new CompetitionCapture(isolated,telemetry:uploader,modelId:BidModelV2.LoadDefault(null).Id);
                    using(var frame=new Bitmap(1920,1080,PixelFormat.Format32bppArgb)) {
                        for(int x=153;x<164;x++)frame.SetPixel(x,192,Color.FromArgb(255,100,20));
                        var tints=new[]{Color.FromArgb(142,35,37),Color.FromArgb(158,92,31),Color.FromArgb(39,101,120),Color.FromArgb(41,120,39)};
                        for(int i=0;i<4;i++) {
                            var strip=CompetitionCapture.SeatStrip(i);
                            frame.SetPixel(strip.X+18,strip.Y+10,tints[i]);
                            frame.SetPixel(strip.X+49,strip.Y+10,tints[i]);
                            frame.SetPixel(strip.X+30,strip.Y+10,Color.White);
                        }
                        capture.Record("finance_fee_prompt",1,0,null,null,null,frame,vision:library);
                        capture.Record("round_open",1,1,null,null,"private-player-name",frame);
                        capture.Record("round_estimate",1,1,null,880000,"two_matching_reads",null);
                        capture.Record("many_before",1,1,null,null,"before_scroll",frame);
                        var model=BidModelV2.LoadDefault(null);
                        var input=new BidModelInput{number=1,estimate=880000,tier="中等",market_period="day"};
                        capture.Record("model_preview",1,1,null,null,null,null,modelPreview:new BidModelPreview{
                            model_id=model.Id,policy=model.Policy,trained_before=model.TrainedBefore,mode="control",
                            input=input,decision=model.Decide(input)});
                        capture.Record("bid_observed",1,1,500000,null,"model_ui_transition",null);
                        using(var locked=new PixelFrame(frame,false))
                            capture.RecordReveal(1,1,locked,new long?[]{500000,520000,420000,0});
                        capture.Record("round_close",1,1,null,null,null,frame);
                        DrawAmount(frame,CompetitionCapture.Deal.Left+5,CompetitionCapture.Deal.Top+64,"520,000",library.BidInput.Glyphs);
                        DrawAmount(frame,FinanceVision.SettlementReward.Left+5,FinanceVision.SettlementReward.Top+5,"2,000",library.BidInput.Glyphs);
                        var result=capture.Record("settlement",1,1,500000,500000,"未拍得",frame,vision:library);
                        Check(result.DealPrice==520000 && result.FruitReward==2000,"in-memory OCR reads deal and fruit reward without file evidence");
                        Check(SpinWait.SpinUntil(()=>files().Length==1,3000),"settlement persists before the run ends");
                        capture.Record("finance_settlement_sale_quote",1,1,null,null,"settlement",frame,vision:library);
                        capture.Record("finance_warehouse_before",1,1,null,null,"warehouse",frame,vision:library);
                        capture.Record("round_open",2,1,null,null,null,frame);
                        capture.Record("withdrawn",2,1,null,null,"private-player-name",null);
                        Check(SpinWait.SpinUntil(()=>files().Length==3,3000),"withdrawal and late finance events remain in their own auctions");
                        capture.Record("run_end",2,1,null,null,@"failed: C:\Users\private-player-name",null);
                        capture.Finish();
                    }
                    uploader.StopAndDrain();
                    Check(debug.Count==0 && files().Length==4 && !Directory.Exists(capture.DirectoryPath)
                        && Directory.GetFiles(isolated,"*.png",SearchOption.AllDirectories).Length==0,
                        "no evidence files, no PNGs, no placeholder errors and exactly one run_end");
                }
                var bodies=files().Select(path=>Inflate(File.OpenRead(path))).ToArray();
                // Synthetic client payload for the optional cross-language Worker regression.
                File.WriteAllLines(Path.Combine(root,"tests/output/telemetry-batches.jsonl"),bodies,new UTF8Encoding(false));
                Check(bodies.All(body=>!body.Contains("private-player-name") && !body.Contains(".png") && !body.Contains("Users")
                    && body.Contains("\"schema\":1") && body.Contains(install)),"payload omits arbitrary text, exception paths and image data");
                var batch=Settings.Json.Deserialize<Dictionary<string,object>>(bodies.Single(body=>body.Contains("\"event_kind\":\"settlement\"")));
                var events=Settings.Json.Deserialize<PhaseOneEvent[]>(Settings.Json.Serialize(batch["events"]));
                Check(events.Length==9 && events[1].own_seat_hint==1 && events[1].rank_history_candidates[0].SequenceEqual(new[]{1,2,3,4})
                    && events[2].round_estimate==880000 && events[4].model_preview.decision!=null && events[6].reveal_ocr_candidates[3]==0 && events.Last().reason=="未拍得"
                    && events.All(e=>e.auction_id==(string)batch["auction_id"]),"schema=1 ordered numeric OCR, ranks, explicit zero and settlement");
                var probe=new TcpListener(IPAddress.Loopback,0);
                probe.Start();
                int port=((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                string url="http://127.0.0.1:"+port+"/v1/ingest";
                using(var server=new HttpListener()) {
                    server.Prefixes.Add("http://127.0.0.1:"+port+"/");
                    server.Start();
                    Environment.SetEnvironmentVariable(endpoint,url);
                    using(var sender=new TelemetryUploader(isolated)) {
                        Check(sender.IsConfigured && sender.InstallId==install,"environment override and persistent random install ID");
                        string retry=null;
                        for(int i=0;i<=bodies.Length;i++) {
                            var ctx=Receive(server);
                            var req=ctx.Request;
                            Check(req.HttpMethod=="POST" && req.RawUrl=="/v1/ingest" && req.Headers["Content-Encoding"]=="gzip"
                                && req.Headers["X-Ingest-Token"]=="test-loopback-only","loopback gzip request and ingest token "+i);
                            string received=Inflate(req.InputStream);
                            Check(bodies.Contains(received),"compressed bytes decode to a persisted batch "+i);
                            if(i==0)retry=received;
                            if(i==1)Check(retry==received && files().Length==4,"HTTP 500 retains the queue and retries the identical batch");
                            ctx.Response.StatusCode=i==0?500:200;
                            ctx.Response.ContentLength64=0;
                            ctx.Response.Close();
                        }
                        Check(SpinWait.SpinUntil(()=>files().Length==0,3000),"successful retry drains all pending batches");
                        // Verify >= 5 pending batches are automatically bundled into a single schema=2 HTTP request.
                        string bundleDir=Path.Combine(root,"tests/output/telemetry-bundle-"+Guid.NewGuid().ToString("N"));
                        Environment.SetEnvironmentVariable(endpoint,"https://REPLACE_WITH_YOUR_WORKER.workers.dev/v1/ingest");
                        using(var prep=new TelemetryUploader(bundleDir)) {
                            for(int bi=0;bi<6;bi++)
                                prep.EnqueueAuction("bundle-run","bundle-run:"+(bi+1),null,new object[]{new{schema=1,event_id=bi+1}});
                            prep.StopAndDrain(3000);
                        }
                        Check(Directory.GetFiles(Path.Combine(bundleDir,"telemetry/pending"),"*.json.gz").Length==6,
                            "six offline batches queued prior to bundle upload");
                        Environment.SetEnvironmentVariable(endpoint,url);
                        using(var bundler=new TelemetryUploader(bundleDir)) {
                            var bctx=Receive(server);
                            string bjson=Inflate(bctx.Request.InputStream);
                            var parsed=Settings.Json.DeserializeObject(bjson) as Dictionary<string,object>;
                            var items=parsed!=null&&parsed.ContainsKey("batches")?parsed["batches"] as object[]:null;
                            Check(parsed!=null&&Object.Equals(parsed["schema"],2)&&items!=null&&items.Length==6,
                                "six queued batches are packed into one schema=2 HTTP bundle");
                            bctx.Response.StatusCode=200;
                            bctx.Response.ContentLength64=0;
                            bctx.Response.Close();
                            Check(SpinWait.SpinUntil(()=>Directory.GetFiles(Path.Combine(bundleDir,"telemetry/pending"),"*.json.gz").Length==0,3000),
                                "acknowledged bundle removes all six pending files");
                        }
                        string rejected=Path.Combine(isolated,"telemetry/rejected");
                        foreach(int status in new[]{400,413,415}) {
                            sender.EnqueueAuction("test","test:1",null,new object[]{new{schema=1,event_id=status}});
                            var bad=Receive(server);
                            string first=Inflate(bad.Request.InputStream);
                            string moved=Path.Combine(rejected,Path.GetFileName(files().Single()));
                            bad.Response.StatusCode=status;
                            bad.Response.ContentLength64=0;
                            bad.Response.Close();
                            Check(SpinWait.SpinUntil(()=>File.Exists(moved),2000) && Inflate(File.OpenRead(moved))==first,
                                "permanent HTTP "+status+" isolated intact before the next enqueue");
                            var watch=System.Diagnostics.Stopwatch.StartNew();
                            sender.EnqueueAuction("test","test:2",null,new object[]{new{schema=1,event_id=2}});
                            var next=Receive(server);
                            Check(watch.ElapsedMilliseconds<950 && Inflate(next.Request.InputStream).Contains("\"event_id\":2}"),
                                "new batch bypasses global retry after HTTP "+status);
                            next.Response.StatusCode=200;
                            next.Response.ContentLength64=0;
                            next.Response.Close();
                            Check(SpinWait.SpinUntil(()=>files().Length==0,2000),"healthy queue drained after HTTP "+status);
                        }
                        string broken=Guid.NewGuid().ToString("N")+".json.gz";
                        File.WriteAllText(Path.Combine(pending,broken),"bad gzip");
                        sender.FlushAsync();
                        Check(SpinWait.SpinUntil(()=>File.Exists(Path.Combine(rejected,broken)),2000),
                            "damaged gzip quarantined locally without upload");
                        string locked=Path.Combine(pending,Guid.NewGuid().ToString("N")+".json.gz");
                        using(File.Open(locked,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                            sender.EnqueueAuction("test","test:3",null,new object[]{new{schema=1,event_id=3}});
                            var healthy=Receive(server);
                            Check(Inflate(healthy.Request.InputStream).Contains("\"event_id\":3}"),
                                "locked pending file cannot strand a healthy batch");
                            healthy.Response.StatusCode=200;
                            healthy.Response.ContentLength64=0;
                            healthy.Response.Close();
                            Check(SpinWait.SpinUntil(()=>files().Length==1,2000),"only locked file remains pending");
                        }
                        sender.FlushAsync();
                        Check(SpinWait.SpinUntil(()=>files().Length==0,2000),"unlocked damaged file rechecked independently");
                        sender.EnqueueAuction("test","test:4",null,new object[]{new{schema=1,event_id=4}});
                        var good=Receive(server);
                        Inflate(good.Request.InputStream);
                        sender.EnqueueAuction("test","test:5",null,new object[]{new{schema=1,event_id=5}});
                        Check(SpinWait.SpinUntil(()=>files().Length==2,2000),"a slow response does not block durable writes");
                        sender.EnqueueAuction("test","test:6",null,new object[]{new{schema=1,event_kind="run_end"}});
                        sender.StopAndDrain(0);
                        Check(files().Length==3 && files().Any(f=>Inflate(File.OpenRead(f)).Contains("run_end")),
                            "zero network budget still persists run_end and retains unacknowledged requests");
                        good.Response.Abort();
                    }
                }
                Environment.SetEnvironmentVariable(token,"REPLACE_WITH_YOUR_INGEST_TOKEN");
                CheckWriteRetry(isolated);
                string capped=Path.Combine(isolated,"cap");
                pending=Path.Combine(capped,"telemetry/pending");
                using(var offline=new TelemetryUploader(capped)) {
                    Check(!offline.IsConfigured,"placeholder token never sent");
                    offline.EnqueueAuction("test","test:0",null,new object[]{new{schema=1,event_id=0}});
                    Check(SpinWait.SpinUntil(()=>files().Length==1,3000),"oldest batch committed before capacity test");
                    File.SetLastWriteTimeUtc(files().Single(),DateTime.UtcNow.AddMinutes(-1));
                    for(int i=1;i<=1000;i++)offline.EnqueueAuction("test","test:"+i,null,new object[]{new{schema=1,event_id=i}});
                    offline.StopAndDrain(10000);
                    var retained=files().Select(p=>Inflate(File.OpenRead(p))).ToArray();
                    Check(retained.Length==1000 && !retained.Any(b=>b.Contains("\"event_id\":0}"))
                        && retained.Any(b=>b.Contains("\"event_id\":1000}")),
                        "queue evicts the oldest batch above 1000 and retains the newest");
                }
            } finally {
                Environment.SetEnvironmentVariable(endpoint,previousEndpoint);
                Environment.SetEnvironmentVariable(token,previousToken);
            }
        }
        static void CheckWriteRetry(string root) {
            string folder=Path.Combine(root,"retry"), pending=Path.Combine(folder,"telemetry/pending");
            int failures=0;
            using(var uploader=new TelemetryUploader(folder, message=>{
                if(Interlocked.Increment(ref failures)==1)File.Delete(pending);
            })) {
                Directory.Delete(pending);
                File.WriteAllText(pending,"temporary blocker");
                uploader.EnqueueAuction("test","test:1",null,new object[]{new{schema=1,event_id=1}});
                uploader.StopAndDrain(0);
                Check(failures==1 && Directory.GetFiles(pending,"*.json.gz").Length==1,
                    "transient local write failure retries exactly once without duplicates during shutdown");
            }
            using(var uploader=new TelemetryUploader(folder)) {
                var capture=new CompetitionCapture(folder,telemetry:uploader);
                capture.Record("round_open",1,1,null,null,null,null);
                var producer=new Thread(()=>{
                    Thread.Sleep(60);
                    capture.Record("run_end",1,1,null,null,"completed",null);
                });
                producer.Start();
                uploader.StopAndDrain();
                producer.Join();
                Check(Directory.GetFiles(pending,"*.json.gz").Length==2 &&
                    Directory.GetFiles(pending,"*.json.gz").Any(f=>Inflate(File.OpenRead(f)).Contains("\"completed\"")),
                    "close waits for the active capture to enqueue its final event");
            }
            using(var uploader=new TelemetryUploader(folder)) {
                var capture=new CompetitionCapture(folder,telemetry:uploader);
                capture.Record("round_open",2,1,null,null,null,null);
                uploader.StopAndDrain(0);
                capture.Finish();
                var batches=Directory.GetFiles(pending,"*.json.gz").Select(f=>Inflate(File.OpenRead(f))).ToArray();
                Check(batches.Length==3 && batches.Count(b=>b.Contains("user_stopped_or_closed") &&
                    b.Contains("round_open") && b.Contains("run_end"))==1,
                    "expired shutdown grace seals buffered events and writes one final run_end");
            }
        }
        static void CheckFinance(string root,PatternLibrary lib) {
            CheckNetProfit(root,lib);
            CheckLotClassification();
            var row=new List<PhaseOneEvent>{
                new PhaseOneEvent{event_kind="finance_entry_before",event_id=1,asset_balance=100000},
                new PhaseOneEvent{event_kind="finance_fee_prompt",event_id=2,entry_fee_quote=20000},
                new PhaseOneEvent{event_kind="finance_entry_after",event_id=3,asset_balance=80000},
                new PhaseOneEvent{event_kind="finance_warehouse_before",event_id=4,asset_balance=80000,stock_value=90000},
                new PhaseOneEvent{event_kind="finance_warehouse_after",event_id=5,asset_balance=90000,stock_value=80000}};
            row.Add(new PhaseOneEvent{event_kind="finance_settlement_sale_before",event_id=7,asset_balance=90000});
            row.Add(new PhaseOneEvent{event_kind="finance_settlement_sale_quote",event_id=8,sale_quote=15000});
            row.Add(new PhaseOneEvent{event_kind="finance_settlement_sale_after",event_id=9,asset_balance=105000});
            var cash=FinanceExport.MakeRow("test",row,new PhaseOneEvent{reason="拍得"},70000);
            Check(Equals(cash[19],15000L),"settlement sale is confirmed only when the displayed quote matches the wallet change");
            row[7].asset_balance=106000;
            Check(FinanceExport.MakeRow("test",row,null,null)[19]==null,"extra settlement cash is not counted as sale income");
            Check(Equals(cash[2],70000L)&&Equals(cash[6],20000L)&&Equals(cash[12],10000L)&&Equals(cash[16],80000L),
                "payment, entry cost, warehouse receipts and remaining inventory are independent");
            row[2].asset_balance=90000;
            row[4].stock_value=null;
            cash=FinanceExport.MakeRow("test",row,new PhaseOneEvent{reason="未拍得"},70000);
            Check(Equals(cash[2],0L)&&cash[6]==null&&cash[12]==null&&Equals(cash[13],10000L),
                "unexplained wallet change is not recorded as a fee or a confirmed sale; a loss has zero acquisition payment");
            row.Add(new PhaseOneEvent{event_kind="finance_entry_before",event_id=6,asset_balance=90000});
            Check(FinanceExport.Difference(row,"finance_entry_before","finance_entry_after",true)==null,
                "repeated matching does not join balances from separate attempts");
        }
        static void CheckNetProfit(string root,PatternLibrary lib) {
            Check(FinanceReading.AdmissionCost(271243928,271223928,null)==20000
                &&FinanceReading.AdmissionCost(null,null,5000)==5000
                &&!FinanceReading.AdmissionCost(100000,95000,20000).HasValue,
                "admission matches actual wallet differences or an observed quote and rejects mismatches");
            var io=new FullFlowGame("lobby"){RoundsBeforeSettlement=1,LoseAuction=true,SettlementCloseFailures=1};
            io.FinanceProbe=(kind,s,r)=>{
                switch(kind){
                    case "finance_stock_check_before":return new FinanceReading{Wallet=1000000};
                    case "finance_stock_refill_after":case "finance_entry_before":return new FinanceReading{Wallet=990000};
                    case "finance_entry_after":case "finance_tool_use_before":return new FinanceReading{Wallet=970000};
                    case "finance_tool_use_after":return new FinanceReading{Wallet=969000};
                    case "settlement":return new FinanceReading{FruitReward=40052};
                    default:return new FinanceReading();
                }
            };
            var events=new List<string>();
            var engine=new AuctionEngine(new Settings{MaxSessions=1,Instruments="4"},io,events.Add,null);
            engine.Run();
            Check(engine.TotalSpread==0&&engine.TotalNet==9052&&events.Last(x=>x.StartsWith("净盈亏累计"))=="净盈亏累计9052",
                "one losing auction books refill, use and admission costs plus fruit exactly once through settlement retries");
        }
        static void CheckSettlementWarehouse(){
            // Same wallet change and quoted total as the redundant visit in match 32.
            const long value=2132183,before=268924590,after=271056773;
            var settings=new Settings{MaxSessions=2,Instruments="0",SellLowRed=true,SellBelow=3000000};
            foreach(var remaining in new[]{false,true}){
                var game=new FullFlowGame("lobby"){RoundsBeforeSettlement=1,SettlementValue=value,SettlementExitFailures=1};
                game.FinanceProbe=(kind,s,r)=>{
                    if(kind=="finance_settlement_sale_before")return new FinanceReading{Wallet=before};
                    if(kind=="finance_settlement_sale_quote")return new FinanceReading{SaleQuote=remaining?800000:value};
                    if(kind=="finance_settlement_sale_lobby")return new FinanceReading{Wallet=after};
                    return new FinanceReading();
                };
                var events=new List<string>();
                new AuctionEngine(settings,game,events.Add,null).Run();
                Check(game.Matches==2&&game.SettlementSelections==2&&game.SettlementConfirms==2
                    &&game.WarehouseVisits==(remaining?1:0),
                    remaining?"partial settlement sales still process the warehouse next match":
                              "confirmed full settlement sales skip the warehouse and exit retries do not repeat sale inputs");
                Check(events.Any(s=>s.Contains("跳过仓库出售"))==!remaining,"the backend logs only verified full-sale skips");
            }
            var unverified=new FullFlowGame("lobby"){RoundsBeforeSettlement=1,SettlementValue=value};
            unverified.FinanceProbe=(kind,s,r)=>{
                if(kind=="finance_settlement_sale_before")return new FinanceReading{Wallet=before};
                if(kind=="finance_settlement_sale_quote")return new FinanceReading{SaleQuote=value};
                if(kind=="finance_settlement_sale_lobby")return new FinanceReading{Wallet=after-1};
                return new FinanceReading();
            };
            new AuctionEngine(settings,unverified,x=>{},null).Run();
            Check(unverified.WarehouseVisits==1,"a full selection without matching proceeds keeps the warehouse fallback");
        }
        static void CheckLotClassification() {
            var old=Settings.Json.Deserialize<Settings>("{\"BaseBid\":650000}");
            Check(old.BidFor(LotSize.Low)==650000&&old.BidFor(LotSize.Medium)==650000&&old.BidFor(LotSize.High)==650000,
                "legacy single preset initializes all three price tiers");
            var feature=new Feature{Rect=new[]{1315,210,1887,778},Color="FFFFFF",Offsets="",Similarity=1};
            var pixels=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);
            pixels.SetPixel(1580,608,Color.White);pixels.SetPixel(1595,609,Color.White);
            using(var bounded=new PixelFrame(pixels)){
                Check(bounded.Find(feature,minY:210,maxY:608)==new Point(1580,608)
                    &&bounded.Find(feature,minY:609,maxY:778)==new Point(1595,609),
                    "lower-row scan finds hits even when the same feature also occurs in upper rows");
            }
            var zero=new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="0000",Weight=1}}};
            var opts=new Settings{BaseBidLow=1000000,BaseBid=1200000,BaseBidHigh=1400000,Instruments="0",MaxSessions=1};
            foreach(var sample in new[]{
                new { Initial=new[]{LotSizeVision.Row8-1}, Middle=new int[0], Bottom=new int[0], Bid=1000000L,Label="少",Next=1050000L },
                new { Initial=new[]{LotSizeVision.Row8-1}, Middle=new int[0], Bottom=new[]{LotSizeVision.Row2-1}, Bid=1200000L,Label="中等",Next=1260000L },
                new { Initial=new[]{LotSizeVision.Row8-1}, Middle=new[]{LotSizeVision.Row8}, Bottom=new int[0], Bid=1200000L,Label="中等",Next=1260000L },
                new { Initial=new[]{LotSizeVision.Row8-1,LotSizeVision.Row8}, Middle=new int[0], Bottom=new int[0], Bid=1200000L,Label="中等",Next=1260000L },
                new { Initial=new int[0], Middle=new int[0], Bottom=new[]{LotSizeVision.Row2-1}, Bid=1200000L,Label="中等",Next=1260000L },
                new { Initial=new[]{LotSizeVision.Row8}, Middle=new int[0], Bottom=new[]{LotSizeVision.Row2-1,LotSizeVision.Row2}, Bid=1400000L,Label="多",Next=1540000L }
            }) {
                var g=new FullFlowGame("lobby",true){TopGridY=sample.Initial,MiddleGridY=sample.Middle,BottomGridY=sample.Bottom};
                var log=new List<string>();
                new AuctionEngine(opts,g,log.Add,null,zero).Run();
                int detected=log.FindIndex(s=>s.StartsWith("藏品档位："+sample.Label+"；"));
                int firstBid=log.FindIndex(s=>s=="出价"+sample.Bid);
                Check(detected>=0&&firstBid>detected&&g.Pad.Confirmed[0]==sample.Bid&&g.Pad.Confirmed[1]==sample.Next
                    &&g.GridDown==16&&g.GridUp==16
                    &&g.GridProbesAfterFirstBid==0&&log.Count(x=>x.StartsWith("藏品档位："))==1,
                    "lot preset "+sample.Label+" is selected once before bidding (next="+g.Pad.Confirmed[1]+")");
            }
            var reportedPreset=new Settings{BaseBidLow=200000,BaseBid=660000,BaseBidHigh=910000,Instruments="0",MaxSessions=1};
            var fixedTail=new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="0001",Weight=1}}};
            foreach(string venue in new[]{"p42771","p42787"}) {
                var game=new FullFlowGame("lobby",true){
                    VenueFeature=venue,Estimate=270299,TopGridY=new[]{LotSizeVision.Row8},BottomGridY=new[]{LotSizeVision.Row2}
                };
                var log=new List<string>();
                new AuctionEngine(reportedPreset,game,log.Add,null,fixedTail).Run();
                Check(log.Contains("藏品档位：多；本场使用预设 910000")
                    &&game.Pad.Confirmed.FirstOrDefault()==910001,
                    "large lot keeps the configured preset at "+venue+" (submitted="+game.Pad.Confirmed.FirstOrDefault()+")");
            }
        }
        static void CheckModelPreview(string root,PatternLibrary library) {
            var history=new BidModelHistory();
            history.Open(1,1,2,null);
            history.Estimate(1,1,420000);history.Submitted(1,1,650000);
            history.Reveal(1,1,new long?[]{450000,650000,0,null});
            history.Open(1,2,2,new[]{new[]{2,1,3,4}});
            var incomplete=history.Input(1,2,500000,LotSize.Medium);
            Check(incomplete.previous_own==650000&&incomplete.previous_estimate==420000
                &&incomplete.previous_rank==1&&!incomplete.previous_rival.HasValue,
                "model input retains rank and own bid when one exact rival is missing");
            history.Reveal(1,1,new long?[]{null,null,null,610000});
            Check(history.Input(1,2,500000,LotSize.Medium).previous_rival==610000,
                "model takes the largest of three confirmed rivals and treats an explicit zero as observed");
            history.Reveal(1,1,new long?[]{null,null,null,611000});
            Check(!history.Input(1,2,500000,LotSize.Medium).previous_rival.HasValue
                &&!history.Input(2,1,500000,LotSize.Medium).previous_own.HasValue,
                "conflicting reveals and previous auctions cannot populate model opponents");
            var game=new FullFlowGame("lobby",true);
            int calls=0;
            game.ModelPreview=(session,round,estimate,tier)=>{
                if(game.Pad.Confirmed.Count==round-1&&estimate>0)calls++;
                return new BidModelDecision{action="withdraw"};
            };
            var tails=new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="0000",Weight=1}}};
            var settings=new Settings{Instruments="0",MaxSessions=1,BaseBid=1100000};
            new AuctionEngine(settings,game,x=>{},null,tails).Run();
            Check(calls==5&&game.Pad.Confirmed.Count==5&&game.Pad.Confirmed[0]==1100000,
                "five model previews occur at pre-bid time while the legacy flow still submits its quotes");
        }
        static void CheckModelRoundStrategy(string root){
            Check(BidModelV2.CloseThreshold(500000,20)==1000001&&BidModelV2.CloseThreshold(500000,16)==800001
                &&BidModelV2.CloseThreshold(500000,13)==650001&&BidModelV2.CloseThreshold(500000,11)==550001,
                "early closure thresholds strictly exceed each round multiplier");
            string tacticalPath=Path.Combine(root,"tests/output/tactical-model.json");
            File.WriteAllText(tacticalPath,Settings.Json.Serialize(new {
                version=2,round_aware=true,policy="capital_preserving",
                style_steps=new Dictionary<string,long[]>{{"3",new long[]{10000}}},
                examples=Enumerable.Range(0,24).Select(i=>new {
                    number=3,estimate=550000,previous_rival=300000,previous_own=300000,
                    rival=500000,rival_second=410000,value=1200000,next_close_price=950000
                }).ToArray()
            }));
            var tactical=BidModelV2.Load(tacticalPath);
            var state=new BidModelInput{number=3,estimate=550000,previous_rival=300000,previous_own=300000};
            var clean=tactical.Decide(state);
            Check(clean.stance=="early_close"&&clean.price==660000,"known profitable 1.3x immediate close beats continuation");
            state.previous_own=1000000;
            var contested=tactical.Decide(state);
            Check(contested.stance=="continue"&&contested.price<660000&&contested.estimated_counter_attempt==1
                &&contested.estimated_rival_close>0,"opponents targeting our previous high quote deter raising into a counter-bid");
            var model=BidModelV2.LoadDefault(root);
            // Replay the confirmed estimate from 2026-11-27, match 2, round 1.
            const long superRed=16968089, opponentDeal=4999999;
            var opening=model.Decide(new BidModelInput{number=1,estimate=superRed,tier="多"});
            Check(opening.stance=="high_value_block"&&opening.price==5000000&&opening.model_bid_ceiling==12720000
                &&opening.blocked_rival_ceiling==10000000&&opponentDeal<=opening.blocked_rival_ceiling
                &&opening.price<BidModelV2.CloseThreshold(opponentDeal,20)&&!opening.estimated_win.HasValue,
                "historical super-red opening at five million leaves the auction open");
            var threshold=tactical.Decide(new BidModelInput{number=1,estimate=10000000});
            var below=tactical.Decide(new BidModelInput{number=1,estimate=9999999});
            Check(threshold.price==5000000&&threshold.blocked_rival_ceiling==10000000&&below.action=="insufficient",
                "high-value protection starts at a confirmed ten-million estimate");
            var second=model.Decide(new BidModelInput{number=2,estimate=superRed,previous_rival=5000000,previous_own=5000000});
            var higherRival=model.Decide(new BidModelInput{number=2,estimate=superRed,previous_rival=9900000,previous_rank=2,previous_own=5000000});
            Check(second.price==10610000&&second.blocked_rival_ceiling==16976000&&higherRival.price==second.price,
                "round two reverses the confirmed estimate's multiplier independently of the opponent quote");
            var third=model.Decide(new BidModelInput{number=3,estimate=superRed,previous_rival=5000000});
            var fourth=model.Decide(new BidModelInput{number=4,estimate=superRed,previous_rival=5000000});
            Check(third.price==12720000&&third.blocked_rival_ceiling==16536000&&third.reason=="high_value_budget_limit"
                &&fourth.price==12720000&&fourth.blocked_rival_ceiling==13992000&&fourth.reason=="high_value_budget_limit",
                "late-round blocking ceilings reflect the actual budget-capped bid");
            var blindHigh=model.Decide(new BidModelInput{number=3,estimate=superRed});
            Check(blindHigh.action=="insufficient"&&blindHigh.effective_examples==0,
                "unobserved late round abstains instead of blindly firing a high-value block");
            Check(model.Decide(new BidModelInput{number=0,estimate=500000}).action=="insufficient"
                &&model.Decide(new BidModelInput{number=6,estimate=superRed,previous_rival=5000000}).action=="insufficient",
                "unsupported round numbers safely abstain without entering final-round logic");
            var rankFloor=model.Decide(new BidModelInput{number=5,estimate=superRed,previous_rank=2,previous_own=11000000});
            Check(rankFloor.action=="insufficient"||rankFloor.action=="withdraw"||(rankFloor.price.HasValue&&rankFloor.price<=rankFloor.model_bid_ceiling),
                "dark-room high-value final round obeys the unified risk and support gate");
            var last=model.Decide(new BidModelInput{number=5,estimate=superRed,previous_rival=5000000,earlier_rival=5000000,previous_own=5310000});
            Check(!last.round_multiplier.HasValue&&!last.blocked_rival_ceiling.HasValue
                &&(last.action=="withdraw"||last.action=="insufficient"||(last.price.HasValue&&last.price<=last.model_bid_ceiling)),
                "final round passes through unified risk checks without reverse-multiplier reserve");
            var darkMid=model.Decide(new BidModelInput{number=3,estimate=500000,previous_rank=2,previous_own=420000,tier="中等"});
            Check(darkMid.stance!="early_close"&&!darkMid.round_multiplier.HasValue,
                "dark-room rank-only round never fires aggressive multiplier early-close");
            CheckHighValueBudget(model,superRed);
            var history=new BidModelHistory();
            var opponent=new long[]{500000,550000,605000,665500};
            for(int r=1;r<=4;r++){
                history.Open(1,r,2,null);
                history.Submitted(1,r,450000);
                history.Reveal(1,r,new long?[]{320000+46523*r,450000,opponent[r-1],290000+42511*r});
                if(r==3){
                    history.Open(1,4,2,null);
                    var holding=history.Input(1,4,800000,LotSize.Medium);
                    Check(holding.patterned_rival_forecast==665500,"three complete opposing patterns predict the fourth-round leader");
                    var decision=model.Decide(holding);
                    Check(decision.stance=="pattern_hold"&&decision.price>=605000
                        &&decision.price<BidModelV2.CloseThreshold(665500,11),
                        "pattern hold blocks rival early closure without seeking to close immediately");
                }
            }
            history.Open(1,5,2,null);
            var bid=history.Input(1,5,800000,LotSize.Medium);
            var final=model.Decide(bid);
            Check(bid.patterned_rival_forecast==732050
                &&(final.action=="withdraw"||(final.action=="bid"&&final.price<=final.model_bid_ceiling)),
                "final-round patterned candidate passes through unified risk and budget checks");
            history.Reveal(1,3,new long?[]{999999,null,null,null});
            Check(!history.Input(1,5,800000,LotSize.Medium).patterned_rival_forecast.HasValue,
                "one ambiguous seat prevents the all-patterned opponent path");
        }
        static BidModelHistory BudgetReplay(long quote,long? other=2300000,long secondBid=9380000) {
            var history=new BidModelHistory();
            history.Open(1,1,2,null);
            history.Submitted(1,1,5000000);
            history.Reveal(1,1,new long?[]{4500000,5000000,2200000,1500000});
            history.Open(1,2,2,null);
            history.Estimate(1,2,15000000);
            history.Submitted(1,2,secondBid);
            history.Reveal(1,2,new long?[]{quote,secondBid,other,1600000});
            history.Open(1,3,2,null);
            return history;
        }
        static void CheckHighValueBudget(BidModelV2 model,long estimate) {
            long[] quotes={6584912,9465451,12568642};
            long[] expected={6590000,9470000,12570000};
            for(int i=0;i<quotes.Length;i++){
                var history=BudgetReplay(quotes[i]);
                var input=history.Input(1,3,estimate,LotSize.High);
                var decision=model.Decide(input);
                Check(input.rival_budget_candidate==quotes[i]&&input.rival_budget_previous==4500000
                    &&decision.stance=="high_value_budget_edge"&&decision.price==expected[i],
                    "high-value reverse block detects a plausible exact budget quote "+quotes[i]);
            }
            var common=new long[]{9460000,9469999,9465520,9461234};
            Check(common.All(quote=>model.Decide(BudgetReplay(quote).Input(1,3,estimate,LotSize.High)).stance=="high_value_block"),
                "round numbers and conventional edited tails keep the estimate-based block");
            var incomplete=BudgetReplay(9465451,null);
            var chasing=BudgetReplay(9465451,8000000);
            var noBlock=BudgetReplay(9465451,9000000,9000000);
            Check(new[]{incomplete,chasing,noBlock}.All(history=>!history.Input(1,3,estimate,LotSize.High).rival_budget_candidate.HasValue),
                "missing evidence, a chasing seat or absence of an actual block prevent budget-based pricing");
            var raises=BudgetReplay(9465451);
            raises.Submitted(1,3,9470000);
            raises.Reveal(1,3,new long?[]{9512843,9470000,2500000,1700000});
            raises.Open(1,4,2,null);
            var revised=model.Decide(raises.Input(1,4,estimate,LotSize.High));
            Check(revised.stance=="high_value_block"&&revised.price==12720000,
                "a suspected budget leader raising to a new exact amount restores the full defensive bid");
            var capped=model.Decide(BudgetReplay(12568642).Input(1,3,15000000,LotSize.High));
            Check(capped.stance=="high_value_block"&&capped.price==11250000,
                "a suspected rival budget never overrides the own spending cap");
        }
        static void CheckMarketModel(string root){
            string path=Path.Combine(root,"tests/output/market-model.json");
            var rows=Enumerable.Range(0,40).SelectMany(i=>new[]{
                new {number=1,estimate=300000L,rival=400000L,rival_second=210000L,value=1000000L,market_period="night"},
                new {number=1,estimate=300000L,rival=850000L,rival_second=460000L,value=2200000L,market_period="day"},
                new {number=2,estimate=300000L,rival=900000L,rival_second=220000L,value=900000L,market_period="night"}
            }).ToArray();
            File.WriteAllText(path,Settings.Json.Serialize(new{
                version=2,round_aware=true,market_aware=true,round_two_guard=true,policy="capital_preserving",examples=rows
            }));
            var model=BidModelV2.LoadCached(path);
            Check(object.ReferenceEquals(model,BidModelV2.LoadCached(path)),"unchanged model loads reuse one immutable snapshot");
            var day=model.Decide(new BidModelInput{number=1,estimate=300000,market_period="day"});
            var night=model.Decide(new BidModelInput{number=1,estimate=300000,market_period="night"});
            Check(day.value_p50==2200000&&night.value_p50==1000000,"day and night each use their own complete reference pool");
            var guard=model.Decide(new BidModelInput{number=2,estimate=300000,market_period="night",previous_rival=800000});
            Check(guard.stance=="round_two_guard"&&guard.price==570000&&guard.blocked_rival_ceiling==912000
                &&guard.estimated_continue==1,"round two protects the reveal against an otherwise winning 900,000 opponent");
            var fallback=model.Decide(new BidModelInput{number=2,estimate=180000,market_period="day",previous_rival=800000});
            Check(fallback.round_two_floor<=fallback.model_bid_ceiling || (fallback.price.HasValue&&fallback.stance!="round_two_guard"),
                "second-round protection stays within its budget");
            var history=new BidModelHistory();
            history.Open(1,2,2,null);history.UsedInstrument(1,2);history.Open(1,3,2,null);
            var clock=new DateTimeOffset(2026,11,27,3,0,0,TimeSpan.Zero);
            Check(BidModelHistory.MarketPeriod(clock.AddMinutes(-1))=="night"&&BidModelHistory.MarketPeriod(clock)=="day"
                &&history.Input(1,2,300000,LotSize.Medium).instrument_used==true
                &&history.Input(1,3,300000,LotSize.Medium).instrument_used==false,
                "market timing uses UTC+8 and successful instrument use stays in its own round");
            using(var backing=new Bitmap(24,24)){
                using(var first=new PixelFrame(backing,false)){first.Light(4,4);}
                backing.SetPixel(4,4,Color.White);
                using(var second=new PixelFrame(backing,false))
                    Check(second.Light(4,4),"screen backing survives unlock and can be reused for later pixels");
            }
        }
        static void CheckModelControl(string root){
            var io=new FullFlowGame("lobby",true){AllowWithdrawal=true};
            var exact=new long[]{726341,551879,681117,628042,728617};
            var events=new List<string>();
            var config=new Settings{Instruments="0",MaxSessions=1,BaseBid=-1,Raises=null,
                LegacyPricing=true,ExitMode=7,HeartBonus=999999999,ManualTakeover=true};
            io.ModelPreview=(s,r,e,t)=>new BidModelDecision{action="bid",price=exact[r-1]};
            var invalidLegacyTails=new TailLibrary{Rules=new List<TailRule>()};
            new AuctionEngine(config,io,events.Add,null,invalidLegacyTails,modelControlled:true).Run();
            Check(io.Pad.Confirmed.SequenceEqual(exact)&&io.Settled==1&&events.Any(s=>s=="结算结果：拍得")
                &&!events.Any(s=>s.StartsWith("报价基准")||s.StartsWith("下轮保留价")||s.Contains("按设置退出")),
                "model mode settles a complete auction with exact model tails and can lower a price without legacy settings");
            foreach(var action in new[]{"withdraw","insufficient"}){
                var game=new FullFlowGame("lobby",true){AllowWithdrawal=true};
                game.ModelPreview=(s,r,e,t)=>r==1?new BidModelDecision{action="bid",price=486319}:new BidModelDecision{action=action};
                var log=new List<string>();
                new AuctionEngine(config,game,log.Add,null,modelControlled:true).Run();
                Check(game.Pad.Confirmed.SequenceEqual(new long[]{486319})&&game.RefreshWithdrawals==1&&game.Settled==0
                    &&log.Any(s=>s.StartsWith("模型决定退出：")),
                    "model "+action+" exits without sending a replacement preset bid");
            }
            var model=BidModelV2.LoadDefault(root);
            var feature=new BidModelInput{number=4,estimate=600000,previous_own=1000000,previous_estimate=540000,tier="中等"};
            Check(model.NeedsRankFallback(feature),"model requests a current public-rank reading when previous exact reveals are missing");
            feature.previous_rival=250000;feature.earlier_rival=250000;
            var weak=model.Decide(feature);
            feature.previous_rival=1800000;feature.earlier_rival=1800000;
            var strong=model.Decide(feature);
            Check(weak.action=="bid"&&strong.action=="bid"&&weak.price<1000000&&strong.price>weak.price
                &&!model.NeedsRankFallback(feature),"installed learned policy offers different full prices for different opponent evidence");
            var learnedGame=new FullFlowGame("lobby",true){AllowWithdrawal=true};
            var learnedPrices=new List<long>();
            learnedGame.ModelPreview=(s,r,e,t)=>{
                var request=new BidModelInput{number=r,estimate=e,tier=LotSizeVision.Name(t)};
                if(r>1){
                    request.previous_own=learnedGame.Pad.Confirmed.Last();
                    request.previous_estimate=e;request.previous_rival=330000+20000*r;
                }
                var answer=model.Decide(request);
                if(answer.price.HasValue)learnedPrices.Add(answer.price.Value);
                return answer;
            };
            new AuctionEngine(config,learnedGame,x=>{},null,modelControlled:true).Run();
            Check(learnedPrices.Count==5&&learnedGame.Settled==1&&learnedGame.Pad.Confirmed.SequenceEqual(learnedPrices),
                "saved learned model drives all five amount submissions and settlement through the normal engine");
        }
        static void CheckDailyRefresh(string root,PatternLibrary library) {
            var feature=library.Patterns["p1437"];
            using(var empty=new PixelFrame(new Bitmap(1920,1080,PixelFormat.Format32bppArgb)))
                Check(!empty.Find(feature).HasValue,"blank screen does not match the extracted monthly pass prompt");
            var sample=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);
            foreach(var p in PixelFrame.Rules(feature))sample.SetPixel(820+p.X,632+p.Y,Color.FromArgb(p.R,p.G,p.B));
            using(var frame=new PixelFrame(sample))
                Check(frame.Find(feature)==new Point(820,632),"monthly pass pixel feature matches synthesized original colors");
            var before=new DateTime(2026,11,20,4,56,0);
            var atFive=before.AddMinutes(4);
            var config=new Settings{MaxSessions=1,Instruments="0"};
            foreach(var time in new[]{before,atFive.AddMinutes(10),atFive.AddHours(1)}) {
                var normal=new FullFlowGame("lobby",true){ShowRefreshFeatureOnLobby=true};
                new AuctionEngine(config,normal,x=>{},null,clock:()=>time).Run();
                Check(normal.RefreshClicks==0&&normal.Settled==1,"monthly pass signature cannot trigger refresh clicks outside original time window "+time.ToString("HH:mm"));
            }
            var startup=new FullFlowGame("refresh",true){StartAfterRefresh="login"};
            new AuctionEngine(config,startup,x=>{},null,clock:()=>atFive).Run();
            Check(startup.RefreshClicks==1&&startup.LoginClicks==1&&startup.Settled==1,"startup closes the observed refresh prompt, enters the game and settles a full auction");
            var interrupted=new FullFlowGame("lobby",true){InterruptFirstBidForRefresh=true,ShowRewardAfterRefresh=true,StartAfterRefresh="round"};
            var messages=new List<string>();
            new AuctionEngine(config,interrupted,messages.Add,null,clock:()=>atFive).Run();
            Check(interrupted.RefreshClicks==1&&interrupted.RefreshRewardClicks==1&&interrupted.RefreshWithdrawals==1&&interrupted.Pad.Entered.Count==1
                &&interrupted.Pad.Confirms==0&&!interrupted.Pad.PendingConfirm&&!messages.Any(x=>x.StartsWith("出价")),
                "monthly pass interruption after first digit stops input and withdraws without either confirmation");
            var duringEstimate=new FullFlowGame("lobby",true){RefreshAtEstimateRound=2,StartAfterRefresh="round"};
            var resumed=new List<string>();
            new AuctionEngine(new Settings{MaxSessions=1,Instruments="4"},duringEstimate,resumed.Add,null,clock:()=>atFive).Run();
            Check(duringEstimate.RefreshClicks==1&&duringEstimate.Submitted==5&&duringEstimate.Settled==1&&duringEstimate.Instruments==1
                &&resumed.Count(x=>x.StartsWith("第1场,第2回合--"))==1
                &&resumed.Any(x=>x.Contains("重新识别第 2 回合的估价"))
                &&!resumed.Any(x=>x.Contains("步骤异常")),
                "reward appears during second estimate; dismiss and continue the same round without retrying OCR or reusing the instrument");
            foreach(bool revealAfterReward in new[]{false,true}){
                var fifth=new FullFlowGame("lobby",true){
                    RefreshAtEstimateRound=5,ShowRewardAfterRefresh=true,DelayRefreshReward=true,
                    StartAfterRefresh=revealAfterReward?"settlement":"round"
                };
                var events=new List<string>();
                new AuctionEngine(config,fifth,events.Add,null,clock:()=>atFive).Run();
                Check(fifth.RefreshClicks==1&&fifth.RefreshRewardClicks==1&&fifth.Submitted==(revealAfterReward?4:5)
                    &&fifth.Settled==1&&events.Count(x=>x.StartsWith("第1场,第5回合--"))==1
                    &&!events.Any(x=>x.Contains("步骤异常")),
                    "daily reward during fifth estimate resumes "+(revealAfterReward?"settlement":"the same round"));
            }
            foreach(string step in new[]{"map","stock","match","grid","instrument_selection","instrument","settlement","settlement_entry","settlement_ocr","sale","warehouse"}) {
                var game=new FullFlowGame(step=="map"?"home":"lobby",step!="stock"){
                    RefreshAtStep=step,ShowRewardAfterRefresh=true
                };
                int sessions=step=="warehouse"?2:1;
                var events=new List<string>();
                var settings=new Settings{MaxSessions=sessions,Instruments="4",SellLowRed=true,SellBelow=11000000};
                new AuctionEngine(settings,game,events.Add,null,clock:()=>atFive).Run();
                Check(game.RefreshClicks==1&&game.RefreshRewardClicks==1&&game.BlockedRefreshInputs==0
                    &&game.Settled==sessions&&game.Submitted==5*sessions&&game.Instruments==sessions
                    &&events.Count(x=>x.StartsWith("实际价值"))==sessions
                    &&events.Count(x=>x.StartsWith("结算结果："))==sessions
                    &&(step!="warehouse"||game.Sold==1),
                    "monthly pass and reward interrupted "+step+"; automation resumes without repeating completed actions");
            }
            var stuckReward=new FullFlowGame("refresh",true){ShowRewardAfterRefresh=true,StallRefreshReward=true};
            Reject(()=>new AuctionEngine(config,stuckReward,x=>{},null,clock:()=>atFive).Run(),
                "unresponsive follow-up reward stops with its own error");
            Check(stuckReward.RefreshRewardClicks==3&&stuckReward.Submitted==0
                &&stuckReward.Checkpoints.Contains("跨天获得物品未关闭"),"unresponsive reward blocks bids after three close attempts");
            var stuck=new FullFlowGame("refresh",true){StartAfterRefresh="refresh"};
            Reject(()=>new AuctionEngine(config,stuck,x=>{},null,clock:()=>atFive).Run(),"refresh prompt that never clears stops with diagnostics");
            Check(stuck.RefreshClicks==3&&stuck.Matches==0&&stuck.Checkpoints.Contains("跨天月卡未关闭"),"persistent monthly pass uses only three attempts and sends no auction input");
            var claim=new FullFlowGame("lobby",true){LowBalance=true};
            new AuctionEngine(new Settings{MaxSessions=3,Instruments="0"},claim,x=>{},null,
                clock:()=>claim.Settled>=2?atFive:atFive.AddSeconds(-1)).Run();
            Check(claim.Settled==3&&claim.ReliefClaimSessions.SequenceEqual(new[]{0,2}),
                "exhausted relief stays skipped within a game day and is rechecked in the lobby after 05:00");
        }
        static void CheckBidReadbackDelay(){
            const long bid=794444;
            var rules=new TailLibrary{Rules=new List<TailRule>{new TailRule{Pattern="4444",Weight=1}}};
            var settings=new Settings{BaseBid=bid,Instruments="0"};
            var delayed=new FakeGame{Estimate=1};
            int slowClear=8,slowPrefix=9;
            var unknown=new BidInputState{Open=true,Detail="金额数字或千位分隔符布局无效"};
            delayed.RecordedBidFrame=digits=>{
                if(digits==""&&slowClear-->0)return unknown;
                if(digits=="79444"&&slowPrefix-->0)return unknown;
                return null;
            };
            var events=new List<string>();
            new AuctionEngine(settings,delayed,events.Add,null,rules).ProcessRound();
            Check(delayed.Pad.Clears==1&&string.Concat(delayed.Pad.Entered)=="794444"
                &&delayed.Pad.Confirmed.SequenceEqual(new long[]{bid})
                &&events.Count(x=>x.StartsWith("报价画面延迟"))==2,
                "delayed clear and fifth digit readbacks still submit the exact requested amount once");
            var reopen=new FakeGame{Estimate=1};
            reopen.RecordedBidFrame=digits=>digits==""&&reopen.Pad.Clears==1?unknown:null;
            new AuctionEngine(settings,reopen,x=>{},null,rules).ProcessRound();
            Check(reopen.Clicks.Count(x=>x=="1504,550")==1&&reopen.Pad.Clears==2
                &&string.Concat(reopen.Pad.Entered)=="794444"&&reopen.Pad.Confirmed.SequenceEqual(new long[]{bid}),
                "unreadable clear reopens the keypad before typing, then submits the same quote once");
        }
        static void CheckContinuousRecovery(string root){
            const long expected=1230520,initial=240000;
            var settings=new Settings{MaxSessions=1,Instruments="0"};
            var late=new FullFlowGame("lobby",true){RoundsBeforeSettlement=1,BadEstimateReads=4};
            int sleeping=0;late.OnDelay=ms=>{if(++sleeping>350)throw new OperationCanceledException();};
            late.ModelPreview=(s,r,e,t)=>new BidModelDecision{action="bid",price=expected};
            var messages=new List<string>();
            var engine=new AuctionEngine(settings,late,messages.Add,null,modelControlled:true,initialNet:initial,initialProfitIncomplete:true);
            engine.Run(keepRecovering:true);
            Check(messages.Count(m=>m.StartsWith("步骤异常："))==4&&late.Pad.Confirmed.SequenceEqual(new[]{expected})
                &&engine.TotalNet==initial+1500000-expected&&engine.ProfitIncomplete,
                "four recoverable faults resume the same round while preserving the prior app ledger");
            var screenshot=new FullFlowGame("lobby",true){RoundsBeforeSettlement=1};
            screenshot.ModelPreview=late.ModelPreview;
            var unknown=new BidInputState{Open=true,Detail="ambiguous glyph"};
            screenshot.BidReadOverride=digits=>digits=="1230520"?unknown:null;
            messages.Clear();
            new AuctionEngine(settings,screenshot,messages.Add,null,modelControlled:true).Run(keepRecovering:true);
            Check(screenshot.Pad.Confirmed.SequenceEqual(new[]{expected})&&screenshot.Pad.Clears==1
                &&messages.Any(m=>m.StartsWith("独立截图已确认")),
                "fresh independent readback recovers the actual seven-digit bid without retyping or weakening equality");
            var readyAfterFault=new FullFlowGame("lobby",true){RoundsBeforeSettlement=1,SnapshotMatchesRaw=true};
            readyAfterFault.ModelPreview=late.ModelPreview;
            readyAfterFault.BidReadOverride=digits=>digits=="1230520"?unknown:null;
            messages.Clear();
            new AuctionEngine(settings,readyAfterFault,m=>{
                messages.Add(m);
                if(m.StartsWith("步骤异常："))readyAfterFault.BidReadOverride=null;
            },null,modelControlled:true).Run(keepRecovering:true);
            Check(readyAfterFault.Pad.Confirmed.SequenceEqual(new[]{expected})&&readyAfterFault.Pad.Clears==1
                &&messages.Count(m=>m.StartsWith("步骤异常："))==1
                &&messages.Any(m=>m.Contains("已确认第 1 回合")),
                "a recovered keypad with the verified full amount is confirmed without clearing and retyping");
            var waiting=new FullFlowGame("lobby",true){RoundsBeforeSettlement=1,BadEstimateReads=10};
            int pauses=0;bool waitingMode=false;
            waiting.OnDelay=ms=>{if(waitingMode&&++pauses==4)throw new OperationCanceledException();};
            messages.Clear();
            bool cancelled=false;
            try {
                new AuctionEngine(settings,waiting,m=>{
                    messages.Add(m);
                    if(m.StartsWith("步骤异常：")){waitingMode=true;waiting.HidePageAfterFault();}
                },null).Run(keepRecovering:true);
            } catch(OperationCanceledException){cancelled=true;}
            Check(cancelled&&waiting.Pad.Confirms==0&&messages.Count(m=>m.StartsWith("步骤异常："))==1,
                "recovery waits without confirming an amount and accepts a stop request");
            var later=new FullFlowGame("lobby",true){RoundsBeforeSettlement=2};
            later.OnDelay=ms=>{if(++sleeping>700)throw new OperationCanceledException();};
            later.ModelPreview=(s,r,e,t)=>new BidModelDecision{action="bid",price=r==1?expected:900520};
            later.BidReadOverride=digits=>digits=="1230520"?unknown:null;
            later.SnapshotMatchesRaw=true;messages.Clear();
            new AuctionEngine(settings,later,m=>{
                messages.Add(m);
                if(m.StartsWith("步骤异常：")&&later.Submitted==0)later.AdvancePastFault();
            },null,modelControlled:true).Run(keepRecovering:true);
            Check(later.Pad.Confirmed.SequenceEqual(new long[]{900520})&&messages.Any(m=>m.StartsWith("第1场,第2回合")),
                "a later verified round is re-priced before any stale pending amount can be confirmed");
        }
        static IEnumerable<System.Windows.Forms.Control> Descendants(System.Windows.Forms.Control parent){foreach(System.Windows.Forms.Control child in parent.Controls){yield return child;foreach(var nested in Descendants(child))yield return nested;}}
        
        sealed class FullFlowGame:IGame,IGameDiagnostics,IGridProbe,IBidModelObserver,ICompetitionCapture,IAuctionRecoveryVision {
            public Func<string,int,int,FinanceReading> FinanceProbe;
            public Func<string,BidInputState> BidReadOverride;
            public Action<int> OnDelay;
            public bool SnapshotMatchesRaw;
            public int? ReadRoundNumber(){return state=="round"?(int?)(bids+1):null;}
            public bool IsSettlementResult(){return state=="result";}
            public bool IsWarehouse(){return state=="warehouse";}
            public BidInputState ReadBidInputSnapshot(){return SnapshotMatchesRaw?ReadBidInput():Pad.Read();}
            public void AdvancePastFault(){Pad.Open=false;Pad.PendingConfirm=false;bids++;state="round";}
            public void HidePageAfterFault(){Pad.Open=false;state="unknown";}
            public bool LoseAuction;
            public long? MockFruitReward;
            public FinanceReading Observe(string kind,int session,int round,long? ownBid,long? lotValue,string reason) {
                var reading=FinanceProbe==null?new FinanceReading():FinanceProbe(kind,session,round);
                if(kind=="settlement"&&MockFruitReward.HasValue&&!reading.FruitReward.HasValue)reading.FruitReward=MockFruitReward;
                return reading;
            }
            public void PollReveal(int session,int round){}
            public Func<int,int,long,LotSize,BidModelDecision> ModelPreview;
            public BidModelDecision PreviewBid(int session,int round,long estimate,LotSize tier){
                return ModelPreview==null?null:ModelPreview(session,round,estimate,tier);
            }
            public int[] TopGridY=new int[0],MiddleGridY=new int[0],BottomGridY=new int[0];
            public long Estimate=800000,SettlementValue=1500000;
            public string VenueFeature;
            public int GridDown,GridUp,GridProbesAfterFirstBid,GridDistance;
            public int GridStallDistance=16;
            public GridScroll? ReadGridScroll(){
                int end=240+Math.Min(GridDistance*268/12,312);
                return new GridScroll(end-219,end);
            }
            public Point? FindGridFeature(string id,int firstY,int lastY){
                if(bids>0)GridProbesAfterFirstBid++;
                if(state!="round")return null;
                if(id!="p43264")return null;
                foreach(var y in GridDistance==0?TopGridY:GridDistance==16?BottomGridY:MiddleGridY)if(y>=firstY&&y<=lastY)return new Point(1580,y);
                return null;
            }
            public readonly BidPadModel Pad=new BidPadModel();
            public BidInputState ReadBidInput(){
                var visible=Pad.Read();
                return visible.Open&&BidReadOverride!=null?(BidReadOverride(Pad.Digits)??visible):visible;
            }
            string state;int bids,closes;bool submitted,stockBuying,itemSold,stockFull;
            public FullFlowGame(string scene="home",bool full=false){state=scene;stockFull=full;}
            public bool StallMatch,StallBid,StallStock,MissingStock,NoEntry;
            public int RoundsBeforeSettlement=5;
            public bool ShowRefreshFeatureOnLobby,InterruptFirstBidForRefresh,LowBalance,AllowWithdrawal;
            public int RefreshAtEstimateRound;
            public bool ShowRewardAfterRefresh,DelayRefreshReward,StallRefreshReward;
            public string StartAfterRefresh="lobby",RefreshAtStep;
            public int BlockedRefreshInputs;
            bool testInstrumentPanel;
            void InterruptAt(string step,string resume){
                if(RefreshAtStep!=step||RefreshClicks!=0)return;
                state="refresh";
                StartAfterRefresh=resume;
            }
            public int RefreshClicks,RefreshRewardClicks,LoginClicks,RefreshWithdrawals;
            public readonly List<int> ReliefClaimSessions=new List<int>();
            public bool RoundSixBidVisible=true;
            public int EntryAppearsAfterWheels,EntryClickFailures,BadEstimateReads,SettleReadFailures,SettlementCloseFailures,SellFailures;
            public int SettlementExitFailures,SettlementSelections,SettlementConfirms,WarehouseVisits;
            public int Submitted,Stocked,Instruments,Sold,Settled,MapKeys,Matches,StockOpens,MatchClicks,EntryClicks,EntryWheels,EarlyEntryProbes;
            public int SettlementAnimationFrames,AnimationChecks;
            public readonly List<int> EntryWheelAmounts=new List<int>();
            public readonly List<string> Checkpoints=new List<string>();
            public readonly List<string> Snapshots=new List<string>();
            Point? Hit(bool yes,int x=1250,int y=50){return yes?(Point?)new Point(x,y):null;}
            public Point? Find(string id){
                if(id=="p38352")return Hit(state=="home");
                if(id=="p42182")return Hit(state=="map");
                if(id=="p42196")return Hit(state=="entries");
                if(id=="p42219"){if(EntryWheels<9)EarlyEntryProbes++;return Hit(state=="entries"&&!NoEntry&&EntryWheels>=EntryAppearsAfterWheels,510,770);}
                if(id=="p42165"||id=="p42259")return Hit(state=="lobby");
                if(id=="p42278")return Hit(state=="lobby"&&!LowBalance);
                if(id==VenueFeature)return Hit(state=="lobby");
                if(id=="p1437")return Hit(state=="refresh"||(state=="lobby"&&ShowRefreshFeatureOnLobby));
                if(id=="p42839")return Hit(state=="refresh_reward");
                if(id=="p1469")return Hit(state=="login");
                if(id=="p42301"||id=="p42329")return Hit(LowBalance&&state=="lobby");
                if(id=="p42812")return Hit(state=="stock"&&!stockFull);
                if(id=="p42982")return Hit(state=="round"&&!testInstrumentPanel&&(bids!=5||RoundSixBidVisible));
                if(id=="p43055")return Hit(state=="round");
                if(id=="p42845")return Hit(state=="settlement",1400,1010);
                if(id=="p42886"||id=="p42923"){
                    if(state!="result")return null;
                    AnimationChecks++;
                    return Hit(SettlementAnimationFrames>0 && AnimationChecks<=SettlementAnimationFrames,1260,520);
                }
                if(id=="p42905")return Hit(state=="result"&&!LoseAuction);
                if(id=="p42468")return Hit(state=="warehouse"&&!itemSold,1400,500);
                if(id=="p43578")return Hit(state=="warehouse");
                if(id=="p42732")return Hit(state=="warehouse");
                return null;
            }
            public long? ReadEstimate(){if(state=="refresh"||state=="refresh_reward"||state=="reward_loading"||testInstrumentPanel)return null;if(state=="result"){InterruptAt("settlement_ocr","result");if(state=="refresh")return null;if(SettleReadFailures>0){SettleReadFailures--;return null;}return SettlementValue;}if(BadEstimateReads>0){BadEstimateReads--;return null;}return Estimate;}
            public void Click(int x,int y,int delay=100,int count=1){
                if(state=="refresh"&&x==662&&y==768){
                    RefreshClicks++;
                    state=ShowRewardAfterRefresh?(DelayRefreshReward?"reward_loading":"refresh_reward"):StartAfterRefresh;
                    return;
                }
                if(state=="refresh_reward"&&x==960&&y==900){
                    RefreshRewardClicks++;
                    if(!StallRefreshReward)state=StartAfterRefresh;
                    return;
                }
                if(state=="refresh"||state=="refresh_reward"){BlockedRefreshInputs++;return;}
                if(state=="login"&&x==966&&y==927){LoginClicks++;state="home";return;}
                if(state=="leaving"&&x==1160&&y==710){RefreshWithdrawals++;state="lobby";return;}
                if(LowBalance&&state=="lobby"&&x==1649){ReliefClaimSessions.Add(Settled);return;}
                if(state=="round") {
                    Pad.Click(x,y);
                    if(InterruptFirstBidForRefresh&&Pad.Entered.Count==1&&RefreshClicks==0){state="refresh";return;}
                }
                if(state=="map"&&x==120){state="entries";return;}
                if(state=="entries"&&x==510){EntryClicks++;if(EntryClickFailures>0){EntryClickFailures--;return;}state="lobby";return;}
                if(state=="lobby"&&x==533){WarehouseVisits++;state="warehouse";itemSold=false;InterruptAt("warehouse","warehouse");return;}
                if(state=="warehouse"){if(x==1400&&y==905){if(SellFailures>0){SellFailures--;throw new Exception("temporary inventory sale failure");}Sold++;itemSold=true;}if(x==1834)state="lobby";return;}
                if(state=="lobby"&&x==1405){StockOpens++;if(!MissingStock){state="stock";InterruptAt("stock","stock");}stockBuying=false;return;}
                if(state=="stock"){if(x==746)stockBuying=true;if(x==1166&&stockBuying){Stocked++;stockFull=!StallStock;state="lobby";}return;}
                if(state=="lobby"&&x==1525){MatchClicks++;InterruptAt("match","lobby");}
                if(state=="lobby"&&x==1160&&!StallMatch){Matches++;state="round";bids=0;return;}
                if(state=="round"&&x==400&&y==700){
                    Instruments++;stockFull=false;
                    if(RefreshAtStep=="instrument_selection"||RefreshAtStep=="instrument")testInstrumentPanel=true;
                    InterruptAt("instrument_selection","round");
                }
                if(state=="round"&&x==410&&y==968)InterruptAt("instrument","round");
                if(state=="round"&&x==691&&y==153)testInstrumentPanel=false;
                if(state=="round"&&x==1320){submitted=true;return;}
                if(state=="round"&&x==1164&&submitted&&!StallBid){Submitted++;bids++;submitted=false;state="between";return;}
                if(state=="settlement"&&x==1400){
                    InterruptAt("settlement_entry","settlement");
                    if(state=="refresh")return;
                    state="result";Settled++;closes=0;
                    InterruptAt("settlement","result");
                    return;
                }
                if(state=="result"&&x==1836){SettlementSelections++;InterruptAt("sale","result");}
                if(state=="result"&&x==1722&&SettlementCloseFailures>0){SettlementCloseFailures--;throw new Exception("temporary settlement close failure");}
                if(state=="result"&&x==1722)SettlementConfirms++;
                if(state=="result"&&x==1751&&SettlementExitFailures>0){SettlementExitFailures--;throw new Exception("temporary settlement exit failure");}
                if(state=="result"&&x>=1722&&y>=883&&++closes>=4)state="lobby";
            }
            public void Delay(int ms) {
                if(OnDelay!=null)OnDelay(ms);
                if(state=="between")state=bids>=RoundsBeforeSettlement?"settlement":"round";
                if(state=="reward_loading")state="refresh_reward";
                if(state=="round"&&bids+1==RefreshAtEstimateRound&&ms==7500&&RefreshClicks==0)state="refresh";
            }
            public void Key(int key){if(state=="refresh"||state=="refresh_reward"){BlockedRefreshInputs++;return;}if(key==27&&Pad.Open){Pad.Open=false;return;}if(key==27&&state=="round"&&(AllowWithdrawal||(InterruptFirstBidForRefresh&&RefreshClicks>0))){state="leaving";return;}if(key==0x4D&&state=="home"){MapKeys++;state="map";InterruptAt("map","map");}else if(key==27&&(state=="stock"||state=="warehouse"))state="lobby";}
            public void Move(int x,int y){}public Point Cursor(){return new Point(1400,740);}public void Wheel(int n){if(state=="refresh"||state=="refresh_reward"){BlockedRefreshInputs++;return;}if(state=="entries"){EntryWheelAmounts.Add(n);if(n<0)EntryWheels++;else EntryWheels=0;}if(state=="round"){if(n<0){GridDown++;GridDistance=Math.Min(GridStallDistance,GridDistance+1);InterruptAt("grid","round");}else if(n>0){GridUp++;GridDistance=Math.Max(0,GridDistance-1);}}}public void Snapshot(string name){Snapshots.Add(name);}public void Checkpoint(string name){Checkpoints.Add(name);}
        }
        sealed class BidPadModel {
            public bool Open,PendingConfirm;public long PendingValue;public string Digits="";public int Clears,Confirms,DropDigit=-1,Reads;public bool IgnoreClear,CloseAfterDigit;
            public readonly List<long> Confirmed=new List<long>();public readonly List<int> Entered=new List<int>();
            public BidInputState Read(){Reads++;return Open?new BidInputState{Open=true,Value=Digits==""?0:long.Parse(Digits),Empty=Digits=="",Detail=Digits}:BidInputState.Closed();}
            public void Click(int x,int y){
                if(!Open){if(PendingConfirm&&x>=1090&&x<=1240&&y>=680&&y<=745){Confirmed.Add(PendingValue);Confirms++;PendingConfirm=false;return;}if(x>=1660&&y>=975){Open=true;Digits="987";}return;}
                if(x>=1470&&x<=1535&&y>=520&&y<=580){Open=false;return;}
                if(x>=890&&x<=1065&&y>=915){Clears++;if(!IgnoreClear)Digits="";return;}
                if(x>=1180&&x<=1455&&y>=930){PendingValue=Digits==""?0:long.Parse(Digits);PendingConfirm=true;Open=false;return;}
                int digit=-1;
                // Independent button rectangles from the actual keypad screenshot, not engine coordinate arrays.
                if(x>=385&&x<=535&&y>=907&&y<=1018)digit=0;
                if(x>=385&&x<=871&&y>=522&&y<=889){int col=x<545?0:x<710?1:2;int row=y<642?0:y<773?1:2;digit=row*3+col+1;}
                if(digit<0)return;Entered.Add(digit);if(digit!=DropDigit)Digits+=digit.ToString();else DropDigit=-1;if(CloseAfterDigit)Open=false;
            }
        }
        sealed class TicketRandom:Random {readonly int ticket;public TicketRandom(int n){ticket=n;}public override int Next(int maxValue){return ticket%maxValue;}}
        sealed class FakeGame:IGame,IGridProbe {
            bool gridScrolled;
            public GridScroll? ReadGridScroll(){return gridScrolled?new GridScroll(333,552):new GridScroll(21,240);}
            public Point? FindGridFeature(string id,int firstY,int lastY){return null;}
            public readonly BidPadModel Pad=new BidPadModel();
            public Func<string,BidInputState> RecordedBidFrame;
            public BidInputState ReadBidInput() {
                var state=Pad.Read();
                if(!state.Open||RecordedBidFrame==null)return state;
                return RecordedBidFrame(Pad.Digits)??state;
            }
            public long? Estimate=800000;public int Submitted;public bool Replay,Unstable,AlwaysUnstable,CursorMoved,ExitReady,MisleadingColors;bool absent;int reads;
            public readonly List<string> Clicks=new List<string>();public readonly List<int> Keys=new List<int>();
            public Point? Find(string id){
                if(MisleadingColors&&Pad.Open&&(id=="p43487"||id=="p43494"||id=="p43501"))return new Point(1319,813);
                if(id=="estimate_left")return new Point(1790,145);
                if(id=="p43055")return new Point(940,950);
                if(ExitReady&&Keys.Contains(27)&&(id=="p42165"||id=="p42259"))return new Point(1530,970);
                if(Replay&&id=="p42845"&&Submitted>=2)return new Point(1400,1010);
                if(Replay&&id=="p42905"&&Submitted>=2)return new Point(1700,900);
                if(Replay&&id=="p42982"){if(Submitted==0)return new Point(1730,1000);if(!absent){absent=true;return null;}return new Point(1730,1000);}
                return null;
            }
            public long? ReadEstimate(){reads++;if(AlwaysUnstable)return reads%2==0?800001:800000;if(Unstable&&reads>1)return 800001;return Replay&&Submitted>=2?1500000:Estimate;}
            public void Click(int x,int y,int delay=100,int count=1){Clicks.Add(x+","+y);int confirmed=Pad.Confirms;Pad.Click(x,y);if(Pad.Confirms>confirmed)Submitted++;}
            public void Move(int x,int y){}public Point Cursor(){return new Point(CursorMoved?1401:1400,740);}public void Key(int key){Keys.Add(key);if(key==27)Pad.Open=false;}public void Wheel(int n){gridScrolled=n<0;}public void Delay(int ms){}public void Snapshot(string name){}
        }
    }
}
