using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
namespace Hammer {
    public interface IGame {
        Point? Find(string id);long? ReadEstimate();BidInputState ReadBidInput();
        void Click(int x,int y,int delay=100,int count=1);void Move(int x,int y);Point Cursor();
        void Key(int key);void Wheel(int amount);void Delay(int ms);void Snapshot(string name);
    }
    public interface IGameDiagnostics {void Checkpoint(string name);}
    public interface IAuctionAlerts {void HighValueAlert();}
    public static class Win32 {
        public delegate bool EnumProc(IntPtr h,IntPtr p);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p,IntPtr l);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h,StringBuilder b,int n);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder b,int n);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h,int command);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h,out RectangleNative r);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h,ref Point p);
        [DllImport("user32.dll",SetLastError=true)] public static extern bool SetCursorPos(int x,int y);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h,uint flags);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code,uint type);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll",SetLastError=true)] public static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h,int id);
        [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint count,Input[] inputs,int size);
        [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool GetTokenInformation(IntPtr token,int type,IntPtr buffer,int length,out int needed);
        [StructLayout(LayoutKind.Sequential)] public struct RectangleNative{public int Left,Top,Right,Bottom;}
        [StructLayout(LayoutKind.Sequential)] struct MouseInput{public int x,y;public uint data,flags,time;public UIntPtr extra;}
        [StructLayout(LayoutKind.Sequential)] struct KeyboardInput{public ushort key,scan;public uint flags,time;public UIntPtr extra;}
        [StructLayout(LayoutKind.Explicit)] struct InputData{[FieldOffset(0)]public MouseInput mouse;[FieldOffset(0)]public KeyboardInput keyboard;}
        [StructLayout(LayoutKind.Sequential)] struct Input{public uint type;public InputData data;}
        public static int InputSize {get{return Marshal.SizeOf(typeof(Input));}}
        static void Send(Input input){if(SendInput(1,new[]{input},InputSize)!=1)throw new Win32Exception(Marshal.GetLastWin32Error(),"Windows 未接受模拟输入。请检查工具和游戏的权限是否一致。");}
        public static void Mouse(uint flags,int data=0){Send(new Input{type=0,data=new InputData{mouse=new MouseInput{flags=flags,data=unchecked((uint)data)}}});}
        public static void KeyInput(int key,bool release){uint scan=MapVirtualKey((uint)key,0);if(scan==0)throw new Exception("无法映射按键 "+key);Send(new Input{type=1,data=new InputData{keyboard=new KeyboardInput{scan=(ushort)scan,flags=0x8u|(release?2u:0u)}}});}
        public static string Title(IntPtr h){var b=new StringBuilder(512);GetWindowText(h,b,b.Capacity);return b.ToString().Trim();}
        public static int Integrity(uint pid) {
            IntPtr process=OpenProcess(0x1000,false,pid),token=IntPtr.Zero,buffer=IntPtr.Zero;
            if(process==IntPtr.Zero)return -1;
            try {
                if(!OpenProcessToken(process,8,out token))return -1;int size;
                GetTokenInformation(token,25,IntPtr.Zero,0,out size);if(size<=0)return -1;
                buffer=Marshal.AllocHGlobal(size);if(!GetTokenInformation(token,25,buffer,size,out size))return -1;
                IntPtr sid=Marshal.ReadIntPtr(buffer);int count=Marshal.ReadByte(sid,1);if(count<1)return -1;
                return Marshal.ReadInt32(sid,8+4*(count-1));
            }finally{if(buffer!=IntPtr.Zero)Marshal.FreeHGlobal(buffer);if(token!=IntPtr.Zero)CloseHandle(token);CloseHandle(process);}
        }
        public static string IntegrityName(int value){return value<0?"不可读取":value>=0x4000?"系统":value>=0x3000?"管理员":value>=0x2000?"普通": "低权限";}
        public static IntPtr Locate(string hint) {
            IntPtr found=IntPtr.Zero;int count=0;
            EnumWindows((h,p)=>{if(!IsWindowVisible(h))return true;string title=Title(h);
                if(title.Equals(hint,StringComparison.OrdinalIgnoreCase)||title.StartsWith(hint+" ",StringComparison.OrdinalIgnoreCase)||(hint=="异环"&&title.Equals("NTE",StringComparison.OrdinalIgnoreCase))){found=h;count++;}return true;},IntPtr.Zero);
            if(count==0)throw new Exception("未找到可见的“"+hint+"”窗口，请先打开游戏。");
            if(count>1)throw new Exception("找到多个“"+hint+"”窗口，请关闭多余的游戏窗口后重试。");return found;
        }
        public static Rectangle Bounds(IntPtr h) {
            RectangleNative r;Point p=Point.Empty;
            if(!IsWindow(h)||!GetClientRect(h,out r)||!ClientToScreen(h,ref p))throw new Exception("游戏窗口已失效");
            if(r.Right-r.Left!=1920||r.Bottom-r.Top!=1080)throw new Exception("游戏客户区必须为 1920×1080，当前为 "+(r.Right-r.Left)+"×"+(r.Bottom-r.Top));
            return new Rectangle(p.X,p.Y,1920,1080);
        }
    }
    public sealed class NativeGame:IGame,IGameDiagnostics,IAuctionAlerts,ICompetitionCapture,IGridProbe,IBidModelObserver,IAuctionRecoveryVision,IDisposable {
        readonly IntPtr handle;readonly CancellationToken token;readonly PatternLibrary library;
        readonly Action<string> log;readonly string root;Rectangle bounds;PixelFrame cached;Bitmap captureSurface;long capturedAt;
        public static IntPtr PrepareWindow(Settings s,Action<string> log) {
            IntPtr h=Win32.Locate(s.WindowTitle);uint pid;Win32.GetWindowThreadProcessId(h,out pid);
            int own=Win32.Integrity((uint)Process.GetCurrentProcess().Id),other=Win32.Integrity(pid);
            log("窗口绑定："+Win32.Title(h)+"，PID="+pid+"，工具权限="+Win32.IntegrityName(own)+"，游戏权限="+Win32.IntegrityName(other));
            if(own>=0&&other>own)throw new Exception("游戏权限高于工具。请右键“即刻落槌.exe”选择“以管理员身份运行”后再开始。");
            if(Win32.IsIconic(h)){Win32.ShowWindowAsync(h,9);Thread.Sleep(150);}
            Win32.SetForegroundWindow(h);
            for(int i=0;i<8&&Win32.GetForegroundWindow()!=h;i++)Thread.Sleep(25);
            if(Win32.GetForegroundWindow()!=h||Win32.IsIconic(h))throw new Exception("无法激活游戏，请切回游戏后按全局 F10 开始。");
            var rect=Win32.Bounds(h);log("游戏已就绪：客户区 "+rect+"；已激活窗口，开始识别。");return h;
        }
        readonly Action<int,int,long?[]> revealNotice;
        readonly Action<int,int,long?> settlementNotice;
        readonly BidModelV2 bidModel;
        readonly bool modelControlled, saveEvidenceCrops;
        readonly Func<string> screenshotDirResolver;
        readonly string defaultScreenshotDir;
        BidModelDecision previewDecision;
        readonly BidModelHistory modelHistory=new BidModelHistory();
        string previewCacheKey;
        static string PreviewInputKey(int session,BidModelInput input) {
            return session+"|"+input.number+"|"+input.estimate+"|"+input.tier+"|"+input.previous_rival
                +"|"+input.earlier_rival+"|"+input.previous_own+"|"+input.previous_rank
                +"|"+input.previous_estimate+"|"+input.patterned_rival_forecast
                +"|"+input.rival_budget_candidate+"|"+input.rival_budget_previous
                +"|"+input.market_period+"|"+input.instrument_used;
        }
        public NativeGame(Settings s,PatternLibrary lib,CancellationToken ct,Action<string> logger,string directory,IntPtr prepared=default(IntPtr),
            Action<int,int,long?[]> reveal=null,Action<int,int,long?> settlement=null,bool modelControlled=true,
            TelemetryUploader telemetry=null,bool saveEvidenceCrops=false,Func<string> screenshotDir=null) {
            this.saveEvidenceCrops=saveEvidenceCrops;
            this.modelControlled=modelControlled;
            screenshotDirResolver=screenshotDir;
            defaultScreenshotDir=s.ResolveScreenshotDir(directory);
            revealNotice=reveal;settlementNotice=settlement;
            handle=prepared==IntPtr.Zero?PrepareWindow(s,logger):prepared;library=lib;token=ct;log=logger;root=directory;bounds=Win32.Bounds(handle);
            var modelPath=Path.Combine(root,BidModelV2.RelativePath);
            if(modelControlled||File.Exists(modelPath)) {
                try {
                    bidModel=BidModelV2.LoadDefault(root);
                    log((modelControlled?"出价模型已接管":"出价模型旁路记录已启用")+"："+bidModel.Id);
                } catch(Exception ex){
                    if(modelControlled)throw new InvalidDataException("模型文件无法加载，竞拍未启动："+ex.Message,ex);
                    log("出价模型加载失败，竞拍继续："+ex.Message);
                }
            }
            competition=new CompetitionCapture(Path.Combine(root,"logs/competition-phase1"),
                saveEvidenceCrops,telemetry,bidModel==null?null:bidModel.Id);
        }
        [DllImport("winmm.dll",CharSet=CharSet.Unicode)] static extern bool PlaySound(string file,IntPtr module,uint flags);
        public void HighValueAlert(){string sound=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Media/Alarm04.wav");if(File.Exists(sound))PlaySound(sound,IntPtr.Zero,0x20003);else System.Media.SystemSounds.Exclamation.Play();}
        readonly CompetitionCapture competition;
        readonly RevealTracker revealTracker=new RevealTracker();
        readonly RevealEvidenceWindow revealEvidence=new RevealEvidenceWindow();
        long revealPolledAt;
        public void PollReveal(int session,int round) {
            if(token.IsCancellationRequested||Win32.GetForegroundWindow()!=handle||Win32.IsIconic(handle))return;
            long now=Stopwatch.GetTimestamp();
            if((now-revealPolledAt)*1000.0/Stopwatch.Frequency<75)return;
            revealPolledAt=now;
            try {
                var frame=Capture();
                var samples=CompetitionCapture.ReadReveal(frame,library.BidInput);
                bool first;
                var ready=revealTracker.Pending(session,round,samples,out first);
                long ms=(long)(now*1000.0/Stopwatch.Frequency);
                bool any=false;foreach(var amount in samples)if(amount.HasValue){any=true;break;}
                bool periodic=revealEvidence.Due(session,round,ms,any);
                if((ready==null&&!first&&!periodic)||token.IsCancellationRequested||Win32.GetForegroundWindow()!=handle)return;
                competition.RecordReveal(session,round,frame,ready,!first&&periodic);
                revealEvidence.Saved(ms);
                revealTracker.Commit(ready);
                if(ready!=null){
                    if(bidModel!=null)modelHistory.Reveal(session,round,ready);
                    if(revealNotice!=null)revealNotice(session,round,ready);
                }
            } catch(OperationCanceledException){throw;}
            catch(Exception ex){log("揭价采集失败（竞拍继续）："+ex.Message);}
        }
        public Point? FindGridFeature(string id,int firstY,int lastY){return LotSizeVision.FindSlotEdge(Capture(),library.Patterns[id],firstY,lastY);}
        GridScroll? IGridProbe.ReadGridScroll(){return LotSizeVision.ReadScroll(Capture());}
        BidModelDecision IBidModelObserver.PreviewBid(int session,int round,long estimate,LotSize tier) {
            if(bidModel==null)return null;
            BidModelDecision decision=null;
            try {
                var input=modelHistory.Input(session,round,estimate,tier);
                string key=PreviewInputKey(session,input);
                if(previewDecision!=null&&previewCacheKey==key&&(!modelControlled||!bidModel.NeedsRankFallback(input)))
                    return previewDecision;
                if(modelControlled&&bidModel.NeedsRankFallback(input)){
                    using(var frame=Capture().CopyPixels()){
                        var ranks=CompetitionCapture.ReadRankHistory(frame);
                        var seat=CompetitionCapture.ReadOwnSeat(frame);
                        if(ranks!=null&&seat.HasValue){
                            modelHistory.Open(session,round,seat,ranks);
                            input=modelHistory.Input(session,round,estimate,tier);
                            key=PreviewInputKey(session,input);
                            if(input.previous_rank.HasValue){
                                competition.Record("model_rank_refresh",session,round,null,null,"missing_exact_opponents",frame);
                            }
                        }
                    }
                    if(previewDecision!=null&&previewCacheKey==key)return previewDecision;
                }
                decision=bidModel.Decide(input);
                previewCacheKey=key;previewDecision=decision;
                competition.Record("model_preview",session,round,null,null,null,null,modelPreview:new BidModelPreview {
                    model_id=bidModel.Id,policy=bidModel.Policy,trained_before=bidModel.TrainedBefore,mode=modelControlled?"control":"preview",input=input,decision=decision
                });
                string recommendation=decision.action=="bid"?"报价 "+decision.price:decision.action=="withdraw"?"退出":"样本不足";
                string intent=decision.stance=="high_value_block"?"高价值反倍率卡位，可挡对手报价至 "+decision.blocked_rival_ceiling:
                    decision.stance=="high_value_budget_edge"?"对手疑似资金见顶（上轮 "+input.rival_budget_candidate+"），小幅超价":
                    decision.stance=="high_value_final"?"高价值末轮卡价":
                    decision.stance=="round_two_guard"?"第二轮守价，争取第三轮信息，可挡对手报价至 "+decision.blocked_rival_ceiling:
                    decision.stance=="early_close"?"倍率抢仓":decision.stance=="continue"?"继续竞价":
                    decision.stance=="pattern_hold"?"三席疑似公式报价，控价等待":decision.stance=="pattern_final"?"三席疑似公式报价，末轮卡位":null;
                if(decision.reason=="high_value_budget_limit")intent+="，已达报价上限";
                log((modelControlled?"模型决策：":"模型建议：")+"第"+session+"场第"+round+"回合 "+recommendation
                    +(intent==null?"":" · "+intent));
            } catch(OperationCanceledException){throw;}
            catch(Exception ex){log("出价模型决策或记录失败："+ex.Message);}
            return decision;
        }
        public FinanceReading Observe(string kind,int session,int round,long? ownBid,long? lotValue,string reason) {
            FinanceReading recorded=null;
            try {
                if(bidModel!=null){
                    if(kind=="round_estimate")modelHistory.Estimate(session,round,lotValue);
                    if(kind=="bid_observed")modelHistory.Submitted(session,round,ownBid);
                    if(kind=="finance_tool_use_after")modelHistory.UsedInstrument(session,round);
                }
                bool withFrame=kind=="round_open"||kind=="settlement"||kind=="round_close"||kind.StartsWith("finance_")||kind.StartsWith("many_");
                if(withFrame&&Win32.GetForegroundWindow()==handle&&!Win32.IsIconic(handle)) {
                    bounds=Win32.Bounds(handle);
                    using(var frame=CaptureBitmap()) {
                        bool stillVisible=Win32.GetForegroundWindow()==handle&&!Win32.IsIconic(handle);
                        recorded=competition.Record(kind,session,round,ownBid,lotValue,reason,stillVisible?frame:null,vision:library);
                        if(kind=="round_open"&&bidModel!=null&&stillVisible&&round>0)
                            modelHistory.Open(session,round,CompetitionCapture.ReadOwnSeat(frame),
                                round>1?CompetitionCapture.ReadRankHistory(frame):null);
                        if(kind=="settlement"&&stillVisible&&settlementNotice!=null)settlementNotice(session,round,recorded.DealPrice);
                        return recorded;
                    }
                }
                return competition.Record(kind,session,round,ownBid,lotValue,reason,null);
            } catch(OperationCanceledException){throw;}
            catch(Exception ex) {
                log("画面识别失败（竞拍继续）："+ex.Message);
                if(recorded!=null)return recorded;
                if(!saveEvidenceCrops)return competition.Record(kind,session,round,ownBid,lotValue,reason,null);
                return new FinanceReading();
            }
        }
        void Invalidate(){if(cached!=null){cached.Dispose();cached=null;}}
        void Guard() {
            token.ThrowIfCancellationRequested();bool reported=false;
            while(Win32.GetForegroundWindow()!=handle||Win32.IsIconic(handle)) {
                if(!Win32.IsWindow(handle))throw new GameWindowClosedException();
                if(!reported){Invalidate();log("等待游戏回到前台，已暂停输入；F12 可全局停止");reported=true;}
                if(token.WaitHandle.WaitOne(100))token.ThrowIfCancellationRequested();
            }
            var next=Win32.Bounds(handle);if(next!=bounds)Invalidate();bounds=next;
            if(reported){Invalidate();log("游戏回到前台，继续");}
        }
        void CaptureInto(Bitmap bitmap) {
            using(var graphics=Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(bounds.Location,Point.Empty,bounds.Size,CopyPixelOperation.SourceCopy);
        }
        Bitmap CaptureBitmap() {
            var bmp=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);
            try{CaptureInto(bmp);return bmp;}catch{bmp.Dispose();throw;}
        }
        PixelFrame Capture() {
            Guard();long now=Stopwatch.GetTimestamp();
            if(cached==null||(now-capturedAt)*1000.0/Stopwatch.Frequency>150){
                Invalidate();
                if(captureSurface==null)captureSurface=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);
                CaptureInto(captureSurface);
                cached=new PixelFrame(captureSurface,false);
                capturedAt=now;
            }
            return cached;
        }
        public Point? Find(string id){var frame=Capture();if(id=="p42219"){double score;var title=ActivityEntryVision.Find(frame,library.ActivityEntry,out score);if(title.HasValue)log("活动入口文字匹配："+title.Value+"，得分 "+score.ToString("F3"));return title;}return frame.Find(library.Patterns[id]);}
        public BidInputState ReadBidInput(){return BidInputVision.Read(Capture(),library.BidInput);}
        int? IAuctionRecoveryVision.ReadRoundNumber(){return AuctionPageVision.ReadRound(Capture());}
        bool IAuctionRecoveryVision.IsSettlementResult(){return AuctionPageVision.IsSettlement(Capture());}
        bool IAuctionRecoveryVision.IsWarehouse(){
            using(var bitmap=Capture().CopyPixels())return FinanceVision.ScreenMatches(bitmap,"warehouse",library);
        }
        BidInputState IAuctionRecoveryVision.ReadBidInputSnapshot(){
            Guard();
            using(var bitmap=CaptureBitmap())
            using(var frame=new PixelFrame(new Bitmap(bitmap)))
                return BidInputVision.Read(frame,library.BidInput);
        }
        public long? ReadEstimate(){string detail;var value=GlyphOcr.Read(Capture(),library.Glyphs,out detail);if(!value.HasValue)log("数字校验失败："+detail);return value;}
        void Position(int x,int y) {
            if(x<0||y<0||x>=1920||y>=1080)throw new Exception("点击坐标超出游戏区域");
            Point target=new Point(bounds.X+x,bounds.Y+y),actual;
            if(!Win32.SetCursorPos(target.X,target.Y)||!Win32.GetCursorPos(out actual)||actual!=target)throw new Exception("鼠标无法移动到游戏坐标，请检查权限或游戏鼠标锁定状态。");
        }
        void CheckPointOwner(int x,int y){var at=Win32.WindowFromPoint(new Point(bounds.X+x,bounds.Y+y));if(at!=handle&&Win32.GetAncestor(at,2)!=handle)throw new Exception("点击位置被其他窗口遮挡，请关闭覆盖游戏的窗口后重新开始。");}
        public void Move(int x,int y){Guard();Position(x,y);Invalidate();}
        public Point Cursor(){Guard();Point p;if(!Win32.GetCursorPos(out p))throw new Exception("无法读取鼠标位置");return new Point(p.X-bounds.X,p.Y-bounds.Y);}
        public void Click(int x,int y,int delay=100,int count=1) {
            Move(x,y);Delay(80);log("输入：点击 "+x+","+y+" ×"+count);
            for(int i=0;i<count;i++) {
                Guard();Position(x,y);CheckPointOwner(x,y);token.ThrowIfCancellationRequested();Win32.Mouse(2);
                // 停止与失焦均不能留下按住的鼠标。
                try{Thread.Sleep(25);}finally{Win32.Mouse(4);Invalidate();}
                if(i+1<count)Delay(100);
            }Delay(delay);
        }
        public void Wheel(int amount){Guard();Point p=Cursor();CheckPointOwner(p.X,p.Y);Win32.Mouse(0x800,amount*120);log("输入：滚轮 "+amount);Invalidate();}
        public void Key(int key){Guard();log("输入：按键 "+key);Win32.KeyInput(key,false);try{Thread.Sleep(30);}finally{Win32.KeyInput(key,true);Invalidate();}}
        public void Delay(int ms){if(token.WaitHandle.WaitOne(ms))token.ThrowIfCancellationRequested();Guard();Invalidate();}
        public void Snapshot(string name){
            Guard();
            try {
                string dir=screenshotDirResolver!=null?screenshotDirResolver():defaultScreenshotDir;
                if(string.IsNullOrWhiteSpace(dir))dir=AppPaths.DefaultScreenshotDir(root);
                Directory.CreateDirectory(dir);
                string path=NextScreenshotPath(dir,name);
                using(var bmp=CaptureBitmap())SaveJpeg(bmp,path,92L);
                log("已保存结算截图："+path);
            } catch(OperationCanceledException) { throw; }
            catch(Exception ex) { log("保存结算截图失败（竞拍继续）："+ex.Message); }
        }
        internal static string NextScreenshotPath(string dir,string prefix,DateTime? now=null) {
            string safePrefix=string.IsNullOrWhiteSpace(prefix)?"hammer_win":prefix;
            string stamp=(now??DateTime.Now).ToString("yyyyMMdd_HHmmss");
            string path=Path.Combine(dir,safePrefix+"_"+stamp+".jpg");
            for(int i=1;File.Exists(path);i++)
                path=Path.Combine(dir,safePrefix+"_"+stamp+"_"+i+".jpg");
            return path;
        }
        internal static void SaveJpeg(Bitmap bmp,string path,long quality) {
            ImageCodecInfo jpeg=null;
            foreach(var codec in ImageCodecInfo.GetImageEncoders()) {
                if(codec.FormatID==ImageFormat.Jpeg.Guid){jpeg=codec;break;}
            }
            if(jpeg==null){bmp.Save(path,ImageFormat.Jpeg);return;}
            using(var encoderParams=new EncoderParameters(1)) {
                encoderParams.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,quality);
                bmp.Save(path,jpeg,encoderParams);
            }
        }
        public void Checkpoint(string name) {
            if(!saveEvidenceCrops)return;
            token.ThrowIfCancellationRequested();
            if(Win32.GetForegroundWindow()!=handle||Win32.IsIconic(handle)){log("诊断："+name+"，游戏不在前台，跳过截图");return;}
            try {
                bounds=Win32.Bounds(handle);string dir=Path.Combine(root,"logs/diagnostics");Directory.CreateDirectory(dir);
                // 固定阶段文件名覆盖最新一张，避免无限运行时堆积截图。
                string path=Path.Combine(dir,name+".png");using(var bmp=CaptureBitmap())bmp.Save(path,ImageFormat.Png);
                using(var src=new Bitmap(path))using(var frame=new PixelFrame(new Bitmap(src))){var text=new StringBuilder();text.AppendLine(DateTime.Now.ToString("O"));text.AppendLine("stage="+name+" window="+Win32.Title(handle)+" bounds="+bounds);
                    var bid=BidInputVision.Read(frame,library.BidInput);text.AppendLine("bidPad="+bid.Open+" value="+bid.Value+" empty="+bid.Empty+" "+bid.Detail);
                    double titleScore;var title=ActivityEntryVision.Find(frame,library.ActivityEntry,out titleScore);text.AppendLine("auctionTitle="+(title.HasValue?title.Value.ToString():"missing")+" score="+titleScore.ToString("F3"));
                    foreach(string id in new[]{"p38352","p42165","p42182","p42196","p42219","p42259","p42845","p42982","p43055","p42839","p1437","p1469"}){var hit=frame.Find(library.Patterns[id]);text.AppendLine(id+"="+(hit.HasValue?hit.Value.ToString():"missing"));}
                    File.WriteAllText(Path.ChangeExtension(path,".txt"),text.ToString(),Encoding.UTF8);
                }log("诊断："+name+" → "+path);
            }catch(Exception ex){log("诊断保存失败："+ex.Message);}
        }
        public void Dispose(){
            try {
                competition.Finish();
            } finally {
                Invalidate();
                if(captureSurface!=null){captureSurface.Dispose();captureSurface=null;}
            }
            if(!saveEvidenceCrops)return;
            try{PhaseOneExport.Export(competition.DirectoryPath,library.BidInput);}
            catch(Exception ex){log("阶段一数据汇总失败，可重新生成："+ex.Message);}
        }
    }
}
