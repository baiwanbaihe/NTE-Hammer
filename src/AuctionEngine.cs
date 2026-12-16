using System;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace Hammer {
    internal interface IAuctionRecoveryVision {
        int? ReadRoundNumber();
        bool IsSettlementResult();
        bool IsWarehouse();
        BidInputState ReadBidInputSnapshot();
    }
    internal sealed class GameWindowClosedException:Exception {
        public GameWindowClosedException():base("游戏窗口已关闭"){}
    }

    // 拍卖流程单独维护；IGame 可替换为离线回放，不依赖界面、原 EXE 或按键精灵。
    public sealed class AuctionEngine {
        Settings config; TailLibrary tails; readonly Func<RuntimePreferences> livePreferences; readonly IGame game; readonly Action<string> log;
        readonly Random random=new Random(); readonly string records;
        readonly Func<DateTime> localNow;
        readonly bool modelControlled;
        readonly IBidModelObserver modelObserver;
        DateTime reliefDay,refreshRewardUntil;
        bool estimateRefreshPending;
        int estimateRefreshPolls,instrumentStep;
        static readonly TimeSpan RefreshFrom=new TimeSpan(4,56,0),RefreshUntil=new TimeSpan(5,10,0);
        public int Session {get;private set;} public int Round {get;private set;}
        public long LastBid {get;private set;} public long TotalSpread {get;private set;} public long TotalNet {get;private set;}
        int admissionSession;
        long? admissionWallet,admissionQuote,stockWallet,toolWallet;
        bool stockReplenished,profitIncomplete;
        public bool ProfitIncomplete{get{return profitIncomplete;}}
        double nextBid; string usedInstruments=""; bool bonus,many,warehouseSalePending,million=true,reliefFinished,takenOver;
        bool pendingStart,inSession,roundArmed=true,settlementArmed=true; int idle,failedStarts; long sessionBase;
        LotSize lotSize=LotSize.Medium;
        DateTime submittedAt=DateTime.MinValue;bool bidClosed;
        bool roundWork,instrumentDone,manualChecked,manyChecked,submitConfirmationIssued,highValueAlerted;long? preparedBid;
        bool stockOpened,stockDone,stockChecked,inventoryOpened;
        bool settlementOpened,settlementRecorded,settlementAccounted,settlementWon;
        bool settlementSalePrepared,settlementSaleSubmitted,settlementSaleSelected;
        bool settlementShotTaken;
        long? settlementValue,settlementFruitReward,fullSaleQuote,fullSaleWallet;
        string settlementResult;
        bool recoverContinuously,roundBidUnverified,resumeTypedBid;
        enum RecoveryPage { Unknown, Lobby, Navigation, Round, Keypad, SettlementEntry, SettlementResult, Reward, Login, Tools, Warehouse }
        sealed class StepInterrupted:Exception {
            public StepInterrupted(string step,Exception cause):base(step,cause){}
        }
        void Retry(string name,Action action,Action repair=null){
            if(!recoverContinuously){Recovery.Run(name,action,repair,game.Delay,log);return;}
            try{action();}
            catch(OperationCanceledException){throw;}
            catch(GameWindowClosedException){throw;}
            catch(StepInterrupted){throw;}
            catch(Exception ex){throw new StepInterrupted(name,ex);}
        }
        public AuctionEngine(Settings settings,IGame io,Action<string> logger,string recordPath,TailLibrary tailRules=null,Func<RuntimePreferences> provider=null,Func<DateTime> clock=null,bool modelControlled=false,long initialNet=0,bool initialProfitIncomplete=false) {
            this.modelControlled=modelControlled;
            TotalNet=initialNet;profitIncomplete=initialProfitIncomplete;
            modelObserver=io as IBidModelObserver;
            if(modelControlled&&modelObserver==null)throw new ArgumentException("模型模式需要模型决策接口");
            config=Settings.Json.Deserialize<Settings>(Settings.Json.Serialize(settings));config.Validate(modelControlled);
            if(modelControlled)config.UseModelDefaults();
            if(!modelControlled){tails=tailRules??new TailLibrary();tails.Validate();sessionBase=config.BaseBid;}
            livePreferences=provider;game=io;log=logger;records=recordPath;
            localNow=clock??(()=>DateTime.Now);reliefDay=localNow().AddHours(-5).Date;
        }
        void RefreshPreferences() {
            if(livePreferences==null)return;var fresh=livePreferences();
            if(!modelControlled&&fresh.Config.BidFor(lotSize)!=config.BidFor(lotSize)){sessionBase=fresh.Config.BidFor(lotSize);nextBid=sessionBase;}
            config=fresh.Config;if(modelControlled)config.UseModelDefaults();else tails=fresh.Tails;
        }
        FinanceReading Observe(string kind,string reason=null,long? ownBid=null,long? lotValue=null) {
            var capture=game as ICompetitionCapture;
            return capture==null?new FinanceReading():capture.Observe(kind,Session,Round,ownBid,lotValue,reason);
        }
        FinanceReading Finance(string kind,string scene,int? session=null,int? round=null) {
            var capture=game as ICompetitionCapture;
            return capture==null?new FinanceReading():capture.Observe("finance_"+kind,session??Session,round??Round,null,null,scene);
        }
        void ReportNet(){log("净盈亏累计"+TotalNet.ToString(CultureInfo.InvariantCulture)+(profitIncomplete?" 部分":""));}
        void BookProfit(string category,long? change) {
            if(!change.HasValue) {
                log("收支未核实："+category);
                if(profitIncomplete)return;
                profitIncomplete=true;
            } else {
                if(change==0)return;
                TotalNet+=change.Value;
                log("收支记账："+category+" "+change.Value.ToString(CultureInfo.InvariantCulture));
            }
            ReportNet();
        }
        void BookInstrument(string category,long? before,long? after) {
            if(!(game is ICompetitionCapture))return;
            long? debit=before-after;
            BookProfit(category,debit>=0?-debit:null);
        }
        void BookAdmission(long? after) {
            if(admissionSession!=Session)return;
            admissionSession=0;
            if(game is ICompetitionCapture)
                BookProfit("入场门票",-FinanceReading.AdmissionCost(admissionWallet,after,admissionQuote));
        }
        void ObserveReveal(){var capture=game as ICompetitionCapture;if(capture!=null&&inSession&&Round>0)capture.PollReveal(Session,Round);}
        public void ObserveEnd(string reason) {Observe("run_end",reason,LastBid==0?(long?)null:LastBid);}
        void Stage(string text){log("流程："+text);}
        void Checkpoint(string name){var diagnostics=game as IGameDiagnostics;if(diagnostics!=null)diagnostics.Checkpoint(name);}
        sealed class RoundRefreshInterruption:Exception {}
        Point? Find(string id){
            if(!roundWork)HandleRefreshPopup();
            return game.Find(id);
        }
        bool Has(string id){return Find(id).HasValue;}
        void CheckRefreshBeforeInput(){
            if(HandleRefreshPopup()&&roundWork)throw new RoundRefreshInterruption();
        }
        void Click(int x,int y,int delay=100,int count=1){CheckRefreshBeforeInput();game.Click(x,y,delay,count);}
        void Key(int key){CheckRefreshBeforeInput();game.Key(key);}
        void Wheel(int amount){CheckRefreshBeforeInput();game.Wheel(amount);}
        bool Wait(string id,int count,int delay) {
            for(int i=0;i<count;i++){if(Has(id))return true;game.Delay(delay);}return false;
        }
        void ResetSession() {Round=0;LastBid=0;nextBid=0;bonus=false;many=false;lotSize=LotSize.Medium;takenOver=false;usedInstruments="";roundArmed=true;idle=0;roundWork=false;estimateRefreshPending=false;estimateRefreshPolls=0;preparedBid=null;instrumentDone=false;instrumentStep=0;submitConfirmationIssued=false;roundBidUnverified=false;resumeTypedBid=false;}
        void BeginSession() {
            ResetSession();Session++;inSession=true;pendingStart=false;
            log("第 "+Session+" 场开始；"+(modelControlled?"模型出价":"预设 "+sessionBase)+"，仪器 "+config.Instruments);
        }
        public void Run(bool keepRecovering=false) {
            recoverContinuously=keepRecovering;
            log("即刻落槌独立版1.4已启动；F12 停止，切出游戏会暂停输入。");
            log("总盈亏累计成交差价、实际仪器支出、果盘奖励和入场门票。");
            ReportNet();
            Stage("识别当前拍卖页面");Checkpoint("启动识别");
            bool routed=false;int consecutiveFaults=0;
            while(true) {
                RefreshPreferences();
                if(config.MaxSessions>0&&Session>=config.MaxSessions&&!inSession)break;
                try {
                    if(!routed){Retry("识别并进入竞拍页面",RouteCurrentPage,RepairNavigation);routed=true;}
                    Retry("识别与推进竞拍",Tick,RepairCurrentPage);
                    consecutiveFaults=0;
                } catch(StepInterrupted ex) {
                    log("步骤异常："+ex.Message+" · "+ex.InnerException.Message);
                    if(consecutiveFaults<12)consecutiveFaults++;
                    RecoverAfterFailure(1000+500*consecutiveFaults);
                    routed=true;
                }
            }
            log("已达到设置的完成局数，停止。");
        }

        RecoveryPage ReadRecoveryPage(out int? displayed) {
            displayed=null;
            if(InRefreshWindow()&&game.Find("p1437").HasValue)return RecoveryPage.Reward;
            if(game.Find("p42845").HasValue)return RecoveryPage.SettlementEntry;
            if(game.Find("p42165").HasValue&&game.Find("p42259").HasValue)return RecoveryPage.Lobby;
            if(game.Find("p38352").HasValue||game.Find("p42182").HasValue||game.Find("p42196").HasValue)return RecoveryPage.Navigation;
            if(game.Find("p1469").HasValue)return RecoveryPage.Login;
            var vision=game as IAuctionRecoveryVision;
            displayed=vision==null?(Round>0?(int?)Round:null):vision.ReadRoundNumber();
            if(displayed.HasValue){
                if(game.ReadBidInput().Open)return RecoveryPage.Keypad;
                if(game.Find("p42982").HasValue||(roundWork&&instrumentStep>0))return RecoveryPage.Round;
                return RecoveryPage.Unknown;
            }
            if((vision!=null&&vision.IsSettlementResult())||game.Find("p42905").HasValue)return RecoveryPage.SettlementResult;
            if(game.Find("p42839").HasValue)return RecoveryPage.Reward;
            if(stockOpened&&game.Find("p42812").HasValue)return RecoveryPage.Tools;
            if(inventoryOpened&&((vision!=null&&vision.IsWarehouse())||game.Find("p42732").HasValue))return RecoveryPage.Warehouse;
            return RecoveryPage.Unknown;
        }
        void DropUnfinishedBid(string reason) {
            if(!roundWork)return;
            Observe("round_interrupted",reason);
            roundBidUnverified=true;
            roundWork=false;preparedBid=null;resumeTypedBid=false;submitConfirmationIssued=false;roundArmed=true;
        }
        bool ResumeKnownPage(RecoveryPage page,int? displayed) {
            switch(page){
                case RecoveryPage.SettlementEntry:
                case RecoveryPage.SettlementResult:
                    DropUnfinishedBid("recovered_to_settlement");
                    if(page==RecoveryPage.SettlementResult)settlementOpened=true;
                    else if(!settlementRecorded)settlementOpened=false;
                    settlementArmed=true;
                    Stage("已确认结算画面，继续结算");
                    return true;
                case RecoveryPage.Lobby:
                case RecoveryPage.Navigation:
                    if(inSession||settlementOpened)FinishInterruptedSession("recovered_to_lobby_or_navigation");
                    else {stockOpened=false;inventoryOpened=false;}
                    pendingStart=false;failedStarts=0;idle=0;
                    Stage(page==RecoveryPage.Lobby?"已确认竞拍大厅，继续准备":"已确认导航画面，继续进入竞拍");
                    return true;
                case RecoveryPage.Round:
                case RecoveryPage.Keypad:
                    if(!displayed.HasValue)return false;
                    if(settlementOpened)FinishInterruptedSession("recovered_from_settlement_to_auction");
                    if(inSession&&displayed.Value<Round){
                        if(displayed.Value!=1)return false;
                        FinishInterruptedSession("recovered_to_new_auction");
                    }
                    if(inSession&&displayed.Value>Round){
                        DropUnfinishedBid("recovered_to_later_round");Round=displayed.Value-1;roundArmed=true;
                    }
                    if(page==RecoveryPage.Keypad&&!roundWork){
                        Click(1504,550,250);
                        return false;
                    }
                    if(roundWork){
                        resumeTypedBid=page==RecoveryPage.Keypad&&preparedBid.HasValue;
                        submitConfirmationIssued=false;
                    }
                    submittedAt=DateTime.UtcNow;idle=0;
                    Stage("已确认第 "+displayed.Value+" 回合，继续当前流程");
                    return true;
                case RecoveryPage.Reward:
                    if(!HandleRefreshPopup()){Key(27);game.Delay(800);}
                    return false;
                case RecoveryPage.Login:
                    EnterFromRefreshLogin();
                    return false;
                case RecoveryPage.Tools:
                case RecoveryPage.Warehouse:
                    BackToLobbyFromStock();
                    return false;
                default:return false;
            }
        }
        void RecoverAfterFailure(int delay) {
            Stage("出现异常 · 暂停输入，等待识别当前画面");
            while(true){
                try{
                    game.Delay(delay);
                    int? firstRound,currentRound;
                    var first=ReadRecoveryPage(out firstRound);
                    if(first==RecoveryPage.Unknown){delay=Math.Min(8000,delay+500);continue;}
                    game.Delay(350);
                    var current=ReadRecoveryPage(out currentRound);
                    if(first==current&&firstRound==currentRound&&ResumeKnownPage(current,currentRound))return;
                }
                catch(OperationCanceledException){throw;}
                catch(GameWindowClosedException){throw;}
                catch(Exception ex){log("恢复过程仍在等待："+ex.Message);delay=Math.Min(8000,delay+500);}
            }
        }

        bool InRefreshWindow() {
            var time=localNow().TimeOfDay;
            return time>RefreshFrom&&time<RefreshUntil;
        }
        bool HandleRefreshPopup() {
            // @01435–01462：只在跨天窗口内确认月卡画面；按原坐标处理，重读后才再次点击。
            if(!InRefreshWindow()||!game.Find("p1437").HasValue)return CloseRefreshReward();
            log("跨天：检测到月卡弹窗，暂停竞拍输入");
            for(int i=0;i<Recovery.Limit;i++) {
                game.Click(662,768,5000,2);
                if(game.Find("p1437").HasValue)continue;
                log("跨天：月卡弹窗已关闭");
                // 领取后的「获得物品」可能在月卡消失后才显示。
                refreshRewardUntil=localNow().AddSeconds(30);
                CloseRefreshReward();
                idle=0;
                return true;
            }
            Checkpoint("跨天月卡未关闭");
            throw new RetryLimitException("跨天月卡弹窗连续三次未关闭，已停止。",new Exception("月卡画面仍然存在"));
        }
        bool CloseRefreshReward() {
            if(localNow()>=refreshRewardUntil||!game.Find("p42839").HasValue)return false;
            log("跨天：检测到获得物品弹窗，点击空白处关闭");
            for(int i=0;i<Recovery.Limit;i++) {
                game.Click(960,900,700);
                if(game.Find("p42839").HasValue)continue;
                refreshRewardUntil=DateTime.MinValue;
                idle=0;
                log("跨天：获得物品弹窗已关闭，重新检查竞拍页面");
                return true;
            }
            Checkpoint("跨天获得物品未关闭");
            throw new RetryLimitException("跨天获得物品弹窗连续三次未关闭，已停止。",new Exception("奖励画面仍然存在"));
        }
        void EnterFromRefreshLogin() {
            log("跨天：检测到登录入口，点击进入游戏");
            for(int i=0;i<Recovery.Limit;i++) {
                Click(966,927,5000);
                for(int poll=0;poll<10;poll++) {
                    if(HandleRefreshPopup())continue;
                    if(Has("p38352")||Has("p42165")||Has("p42845")||Has("p42982")){idle=0;return;}
                    game.Delay(500);
                }
                if(!Has("p1469"))break;
            }
            Checkpoint("跨天未回到游戏");
            throw new RetryLimitException("跨天登录后未识别到游戏页面，已停止。",new Exception("登录未恢复"));
        }
        void FinishInterruptedSession(string reason="daily_refresh_returned_to_other_page") {
            if(inSession&&!settlementRecorded){Record("退出",null);Observe("withdrawn",reason,LastBid==0?(long?)null:LastBid);}
            stockChecked=false;stockDone=false;stockOpened=false;FinishSettlement();
        }
        void RecoverRefreshInterruption(bool interruptedBid) {
            Retry("跨天后重新识别竞拍页面",()=>{
                HandleRefreshPopup();
                if(Has("p42845")){
                    // 已点过二次确认但被遮挡，不能用上一轮价格结算本轮。
                    if(interruptedBid&&submitConfirmationIssued){takenOver=true;log("跨天：本轮报价是否成交未知，保留结算且不计自动差价");}
                    roundWork=false;preparedBid=null;roundArmed=false;return;
                }
                if(Has("p38352")||Has("p42165")||Has("p42182")||Has("p42196")){
                    FinishInterruptedSession();RouteCurrentPage();return;
                }
                if(Has("p42982")||game.ReadBidInput().Open){
                    if(interruptedBid&&recoverContinuously)throw new Exception("月卡打断了报价，重新确认当前回合后继续");
                    if(interruptedBid)Withdraw("跨天月卡打断，本回合停止出价，退出后重新进入大厅");
                    return;
                }
                if(Has("p1469")){EnterFromRefreshLogin();FinishInterruptedSession();RouteCurrentPage();return;}
                if(interruptedBid)throw new Exception("跨天弹窗关闭后，尚未识别到竞拍或大厅页面。");
            },()=>game.Delay(600));
        }

        void NoteEstimateInterrupted() {
            if(!estimateRefreshPending)Observe("round_interrupted","daily_refresh_popup");
            estimateRefreshPending=true;estimateRefreshPolls=0;
        }
        void RecoverAfterRefreshFromLoop(){
            if(roundWork&&!preparedBid.HasValue){NoteEstimateInterrupted();return;}
            RecoverRefreshInterruption(roundWork);
        }
        bool WaitEstimationAfterRefresh(){
            if(HandleRefreshPopup()){NoteEstimateInterrupted();return true;}
            if(!estimateRefreshPending)return false;
            if(Has("p42845")||Has("p38352")||Has("p42165")||Has("p42182")||Has("p42196")||Has("p1469")){
                estimateRefreshPending=false;
                RecoverRefreshInterruption(false);
                return true;
            }
            if(Has("p42982")||instrumentStep>0){
                estimateRefreshPending=false;
                log("跨天：已恢复竞拍画面，重新识别第 "+Round+" 回合的估价");
                return false;
            }
            if(++estimateRefreshPolls>=24){
                Checkpoint("跨天后未恢复竞拍");
                throw new RetryLimitException("跨天弹窗关闭后仍未识别到可继续的竞拍页面，已停止。",new Exception("跨天恢复超时"));
            }
            game.Delay(250);
            return true;
        }
        void Tick() {
                int waitMs=inSession&&Round>0&&!roundWork?Math.Min(config.PollMs,100):config.PollMs;
                game.Delay(waitMs);ObserveReveal();
                if(HandleRefreshPopup()){RecoverAfterRefreshFromLoop();return;}
                bool settlement=Has("p42845");
                if(settlementOpened||(settlement&&settlementArmed)) {Settle();settlementArmed=false;return;}
                if(roundWork){ProcessRound();roundArmed=bidClosed;submittedAt=DateTime.UtcNow;idle=0;return;}
                if(!settlement)settlementArmed=true;
                if(Has("p42165")&&Has("p42259")) {
                    game.Delay(1200);
                    if(Has("p42259"))StartMatch();
                    return;
                }
                if(!inSession&&(Has("p38352")||Has("p42182")||Has("p42196"))){RouteCurrentPage();return;}
                if(Has("p42839")){Key(27);game.Delay(1500);return;}
                bool bid=Has("p42982");
                if(!bid&&InRefreshWindow()&&!Has("p38352")&&!Has("p42182")&&!Has("p42196")&&!game.ReadBidInput().Open&&Has("p1469")){
                    EnterFromRefreshLogin();FinishInterruptedSession();RouteCurrentPage();return;
                }
                if(!bid){roundArmed=true;idle++;if(idle==1)Stage(pendingStart?"等待匹配与进场":"等待回合或结算");if(idle==40)Checkpoint("等待页面");}
                else if(!takenOver&&roundArmed) {
                    if(!inSession)BeginSession();
                    ProcessRound();roundArmed=bidClosed;submittedAt=DateTime.UtcNow;idle=0;
                } else if(!takenOver&&(DateTime.UtcNow-submittedAt).TotalSeconds>45) {
                    throw new Exception("出价按钮长时间未消失，已停止。请检查是否输入成功，并保存诊断截图。");
                }
                if(idle>666)throw new Exception("长时间未识别到拍卖页面，已停止。请在拍卖大厅重新开始。");
        }
        void RepairNavigation() {
            Stage("重新定位活动列表入口");
            if(Has("p42165")||Has("p42982")||Has("p42845")||Has("p38352"))return;
            if(Has("p42196")){game.Move(508,771);Wheel(8);game.Delay(400);return;}
            if(Has("p42182"))return;
            Key(27);game.Delay(800);
        }
        void RepairCurrentPage() {
            if(HandleRefreshPopup()){RecoverAfterRefreshFromLoop();return;}
            if(roundWork){RepairRound();return;}if(settlementOpened){game.Delay(600);return;}
            if(stockOpened||inventoryOpened){BackToLobbyFromStock();stockOpened=false;inventoryOpened=false;return;}
            if(Has("p42839")){Key(27);game.Delay(800);return;}
            if(!inSession)RepairNavigation();else game.Delay(600);
        }
        void RepairRound() {
            if(!preparedBid.HasValue&&WaitEstimationAfterRefresh())return;
            // 保留本轮仪器、报价与回合号；只移开遮挡并重新读取当前页面。
            game.Move(1400,740);game.Delay(600);
            // 已打开的数字键盘留给下一次提交先清空；不凭金额颜色误判并退出本轮。
        }
        void RouteCurrentPage() {
            HandleRefreshPopup();
            if(InRefreshWindow()&&!Has("p38352")&&!Has("p42165")&&!Has("p42982")&&!Has("p42845")
                &&!Has("p42182")&&!Has("p42196")&&!game.ReadBidInput().Open&&Has("p1469"))EnterFromRefreshLogin();
            if(game.ReadBidInput().Open){Stage("关闭遗留报价键盘，重新识别当前回合");Key(27);game.Delay(500);}
            var vision=game as IAuctionRecoveryVision;
            if(recoverContinuously&&vision!=null&&vision.IsSettlementResult()){
                settlementOpened=true;Stage("已识别结算页，接续结算");return;
            }
            if(Has("p42845")){Stage("已识别结算页，接续结算");return;}
            if(Has("p42982")){Stage("已识别竞拍回合，接续出价");return;}
            if(Has("p42165")){Stage("已识别竞拍大厅，准备检查仪器");return;}
            if(Has("p38352"))Stage("已识别主页面，自动打开地图进入竞拍");
            else if(Has("p42196"))Stage("已识别地图玩法列表，定位即刻落槌");
            else if(Has("p42182"))Stage("已识别地图，打开玩法列表");
            else Stage("当前在其他页面，按原版返回主页后进入竞拍");
            Navigate();
        }
        void Home() {
            for(int i=0;i<16;i++) {
                if(Has("p38352"))return;
                Key(27);game.Delay(2200);
            }
            throw new Exception("无法返回游戏主页，请先手动进入拍卖大厅。");
        }
        void Navigate(){Retry("进入即刻落槌",NavigateOnce,RepairNavigation);}
        void NavigateOnce() {
            // @42162–42240：从主页/地图进入即刻落槌，入口卡片以当前截图定位。
            Stage("从地图进入即刻落槌大厅");
            if(Has("p42165"))return;
            if(!Has("p42196")) {
                if(!Has("p42182")) {
                    Home();Stage("主页面 → 打开地图");Key(0x4D);game.Delay(1000);
                    if(!Wait("p42182",30,200))throw new Exception("地图尚未打开，重新返回主页后尝试。");
                }
                Stage("地图 → 打开玩法列表");Click(120,970,1000);
                if(!Wait("p42196",30,200))throw new Exception("都市闲趣列表尚未打开，重新定位入口。");
            }
            Stage("玩法列表 → 定位即刻落槌");
            // 原 @42209-42218：进入都市闲趣后先在内容区下滑九次，再定位入口。
            game.Move(508,771);game.Delay(100);
            for(int i=0;i<9;i++){game.Delay(50);Wheel(-6);}game.Delay(500);Checkpoint("活动列表下滑后");
            for(int scroll=0;scroll<12;scroll++) {
                var entry=Find("p42219");
                if(entry.HasValue) {
                    log("找到即刻落槌入口，点击 "+entry.Value.X+","+entry.Value.Y);Checkpoint("活动入口点击前");
                    Click(entry.Value.X,entry.Value.Y,500);
                    if(Wait("p42165",30,200)){Stage("已进入竞拍大厅，准备检查仪器");return;}
                    log("活动入口点击未响应，重新定位卡片");Checkpoint("活动入口点击未响应");
                    game.Move(508,500);game.Delay(500);
                    var fresh=Find("p42219");
                    if(fresh.HasValue){Click(fresh.Value.X,fresh.Value.Y,500,2);if(Wait("p42165",20,200))return;}
                    break;
                }
                if(scroll==11)break;
                game.Move(508,771);Wheel(2);game.Delay(350);
            }
            Checkpoint("活动入口未定位");throw new Exception("未能进入即刻落槌，正在重新定位活动卡片。");
        }
        void StartMatch(){Retry("大厅准备与匹配",StartMatchOnce,RepairCurrentPage);}
        void StartMatchOnce() {
            RefreshPreferences();Stage("大厅准备与匹配");
            if(pendingStart&&(Has("p42982")||Has("p42845"))){stockChecked=false;stockDone=false;stockOpened=false;return;}
            if(pendingStart&&++failedStarts>3)throw new Exception("匹配连续未开始，请检查本金、会场与匹配提示。");
            lotSize=LotSize.Medium;
            if(fullSaleQuote.HasValue&&fullSaleWallet.HasValue)
                ConfirmFullSale(Finance("settlement_sale_lobby","lobby").Wallet);
            fullSaleQuote=null;fullSaleWallet=null;
            // 独立版补充：到新游戏日后只清低保缓存，仍以现场余额和低保提示决定是否领取。
            var today=localNow().AddHours(-5).Date;
            if(today>reliefDay){reliefDay=today;reliefFinished=false;log("跨天：05:00 后首次进入大厅，重新检查当日低保资格");}
            million=Has("p42278");
            if(!million&&!reliefFinished) {
                log("领取低保");Click(1649,70,1500,2);
                reliefFinished=Has("p42301");if(reliefFinished)log("低保已领完");
                Click(1228,714,800,2);Click(695,714,800,3);
                for(int i=0;i<9&&!Has("p42329");i++)Click(695,714,1000);
            }
            if(warehouseSalePending&&(config.SellLowRed||config.SellMidRed||!million))SellInventory();
            if(!modelControlled)sessionBase=config.BidFor(lotSize);
            EnsureInstruments();
            Checkpoint("匹配前");log("开始匹配");Stage("点击匹配与确认");
            admissionWallet=Finance("entry_before","lobby",Session+1,0).Wallet;
            Click(1525,968,1100,2);
            admissionQuote=Finance("fee_prompt",null,Session+1,0).EntryFee;
            admissionSession=Session+1;
            Click(1160,714,6000,2);
            pendingStart=true;roundArmed=true;idle=0;
            // 大厅特征和可点击匹配按钮同时仍存在，说明没有进入队列。
            for(int i=0;i<8;i++) {
                if(!Has("p42165")||!Has("p42259")){stockChecked=false;stockDone=false;stockOpened=false;Stage("匹配已响应，等待进场");Checkpoint("匹配后");return;}
                game.Delay(350);
            }
            Checkpoint("匹配未响应");
            throw new Exception("点击匹配后页面未变化，将重新识别大厅并尝试匹配；诊断已保存。");
        }

        void BackToLobbyFromStock() {
            for(int i=0;i<3;i++) {
                if(Has("p42165")&&Has("p42259"))return;
                Key(27);game.Delay(800);
            }
            Checkpoint("仪器页面未返回");throw new Exception("仪器页面未返回竞拍大厅，先修正页面再匹配。");
        }
        void EnsureInstruments() {
            if(stockChecked)return;
            if(config.Instruments=="0"||config.Instruments==""){log("仪器检查：设置为不使用仪器，跳过补全");stockChecked=true;return;}
            if(stockDone){FinishStockCheck();return;}
            stockWallet=Finance("stock_check_before","lobby",Session+1,0).Wallet;
            stockReplenished=false;
            Stage("检查仪器是否需要补充");stockOpened=true;Click(1405,848,2000);
            if(Has("p42812")) {
                log("仪器检查：需要补全，执行一键补全与确认");Click(746,962,1500);Click(1166,711,1500);stockDone=true;stockReplenished=true;
            } else {
                if(Has("p42259"))throw new Exception("仪器页面未打开，重新尝试打开仪器页面。");
                log("仪器检查：当前无需补充，退出仪器页");Key(27);game.Delay(800);stockDone=true;
            }
            FinishStockCheck();
        }
        void FinishStockCheck() {
            // 用户要求补全后直接开始，不重新进入仪器页复查。
            BackToLobbyFromStock();
            var after=Finance(stockReplenished?"stock_refill_after":"stock_unchanged_after","lobby",Session+1,0);
            stockChecked=true;stockOpened=false;
            if(stockReplenished)BookInstrument("仪器补货",stockWallet,after.Wallet);
            Stage("仪器已处理，开始匹配");
        }
        void SellItem() {
            if(!Has("p43578"))Click(960,734,1500);
            Click(1400,905,1000);
        }
        void SellInventory() {
            // @42345–42768：拍到藏品后出售选定的低/中价红和低品质藏品。
            Stage("自动出售藏品");log("出售藏品");inventoryOpened=true;Click(533,952,900);
            Finance("warehouse_before","warehouse");
            string[] low={"p42468","p42480","p42492","p42504","p42516","p42528","p42540","p42552","p42564","p42576","p42588","p42600","p42612","p42624","p42636","p42648","p42660","p42672","p42684","p42696","p42708","p42720"};
            string[] mid={"p42390","p42402","p42414","p42426","p42438","p42450"};
            if(config.SellLowRed||config.SellMidRed)for(int page=0;page<16;page++) {
                if(config.SellMidRed)foreach(string id in mid)SellIfVisible(id);
                if(config.SellLowRed)foreach(string id in low)SellIfVisible(id);
                if(Has("p42732"))break;
                game.Move(1553,563);Wheel(-6);game.Delay(500);
            }
            Click(1680,952,700);Click(1799,952,700);
            foreach(int x in new[]{1311,1405,1503})Click(x,870,300);
            if(reliefFinished||million){Click(1596,870,300);Click(1690,870,300);}
            Click(1671,952,2300);Click(1671,952,2300);
            Finance("warehouse_after","warehouse");
            Click(1834,61,1000);inventoryOpened=false;warehouseSalePending=false;
        }
        void SellIfVisible(string id) {
            var p=Find(id);if(p.HasValue){Click(p.Value.X,p.Value.Y,1200);SellItem();}
        }
        public void ProcessRound(){
            Retry("本回合识别与出价",()=>{
                try{ProcessRoundOnce();}
                catch(RoundRefreshInterruption){RecoverAfterRefreshFromLoop();}
            },RepairRound);
        }
        void ProcessRoundOnce() {
            bool newRound=!roundWork;
            if(newRound) {
                RefreshPreferences();bidClosed=false;
                var vision=game as IAuctionRecoveryVision;
                Round=(recoverContinuously&&vision!=null?vision.ReadRoundNumber():null)??(Round+1);
                roundWork=true;instrumentDone=false;instrumentStep=0;manualChecked=false;manyChecked=false;preparedBid=null;submitConfirmationIssued=false;highValueAlerted=false;
            }
            // 原版 @42845、@42982–42994：由结算入口和下一轮出价按钮推进，回合数不设五轮上限。
            if(newRound){log("第"+Session+"场,第"+Round+"回合--"+DateTime.Now.ToString("HH:mm:ss"));Observe("round_open");if(Round==1)BookAdmission(Finance("entry_after","round").Wallet);}Stage("第"+Session+"场第"+Round+"回合 · 识别估价与使用仪器");
            if(!modelControlled&&config.ExitMode>=6&&config.ExitMode<=9&&Round==config.ExitMode-4){Withdraw("按设置退出");return;}
            if(preparedBid.HasValue){SubmitPreparedBid();return;}
            if(WaitEstimationAfterRefresh())return;
            int pos=Pricing.InstrumentPosition(config.Instruments,Round,usedInstruments);
            if(!instrumentDone&&pos>=0) {
                if(instrumentStep==0){
                    log("使用原序号第 "+config.Instruments[Round-1]+" 件仪器");
                    toolWallet=Finance("tool_use_before","round:"+config.Instruments[Round-1]).Wallet;
                    Click(410,1006,1000);instrumentStep=1;
                }
                if(instrumentStep==1){Click(400,new[]{300,440,570,700,830}[pos],500);instrumentStep=2;}
                if(instrumentStep==2){Click(410,968,500);instrumentStep=3;}
                Click(691,153,3500);
                usedInstruments+=config.Instruments[Round-1];instrumentStep=0;
                instrumentDone=true;
                var after=Finance("tool_use_after","round:"+config.Instruments[Round-1]);
                BookInstrument("使用仪器直接扣款",toolWallet,after.Wallet);
            } else if(!instrumentDone)game.Delay(7500);
            instrumentDone=true;
            if(!Has("p43055"))game.Delay(2500);
            // The daily reward can reappear while the estimate is settling, outside the main poll loop.
            if(WaitEstimationAfterRefresh())return;
            long? value=game.ReadEstimate();
            if(!value.HasValue&&WaitEstimationAfterRefresh())return;
            if(!value.HasValue)throw new Exception("未识别到估价数字，等待画面稳定后重读。");
            long estimate=value.Value;
            // 已通过完整字形分割验证，不再用原 DLL 的返回 X 坐标猜测数字位数。
            game.Delay(200);
            if(WaitEstimationAfterRefresh())return;
            var second=game.ReadEstimate();
            if(!second.HasValue&&WaitEstimationAfterRefresh())return;
            if(!second.HasValue||second.Value!=estimate)throw new Exception("两次估价读数不一致，重新读取同一回合。");
            estimate=Math.Min(estimate,30000000);
            if(estimate>5000000&&!highValueAlerted){highValueAlerted=true;var alerts=game as IAuctionAlerts;if(alerts!=null){alerts.HighValueAlert();game.Delay(1500);alerts.HighValueAlert();}log("发现大红了，已播放高价值提示");}
            log("当前估价"+estimate);
            Observe("round_estimate","two_matching_reads",lotValue:estimate);
            if(Round==1&&!manyChecked){
                lotSize=ClassifyLot();
                if(WaitEstimationAfterRefresh())return;
                many=lotSize==LotSize.High;
                if(!modelControlled){sessionBase=config.BidFor(lotSize);nextBid=0;}
                manyChecked=true;
                string tierLabel=LotSizeVision.Name(lotSize);
                Observe("many_result",tierLabel,modelControlled?(long?)null:sessionBase);
                log("藏品档位："+tierLabel+(modelControlled?"；由模型定价":"；本场使用预设 "+sessionBase));
            }
            var decision=modelObserver==null?null:modelObserver.PreviewBid(Session,Round,estimate,lotSize);
            if(modelControlled){
                SubmitModelDecision(decision);
                return;
            }
            if(config.ManualTakeover&&!manualChecked&&!takenOver&&estimate>sessionBase) {
                game.Move(1400,740);log("估价高于预设：10 秒内移动鼠标即可接手本局");
                for(int i=0;i<34;i++) {
                    game.Delay(290);Point c=game.Cursor();
                    if(c.X!=1400||c.Y!=740){takenOver=true;roundWork=false;log("已接手，本局停止自动出价");Observe("manual_takeover");return;}
                }
                log("未接手，继续自动出价");
            }
            manualChecked=true;
            if(Round==config.ExitMode&&estimate<sessionBase){Withdraw("估价低于预设退出");return;}
            Settings current=Settings.Json.Deserialize<Settings>(Settings.Json.Serialize(config));current.BaseBid=sessionBase;
            long bid=Pricing.BaseForRound(current,Round,estimate,nextBid);
            if(!bonus) {
                if(Has("p43416")){bid+=config.HeartBonus;bonus=true;log("发现永恒之心 +"+config.HeartBonus);}
            }
            long basis;string selected;bid=tails.Generate(bid,random,out basis,out selected);
            log("报价基准"+basis+"，随机尾数规则 "+selected+"，尾数 "+(bid-basis).ToString("D4"));
            if(bid<0||bid>999999999)throw new Exception("计算出价超出输入范围，已停止");
            preparedBid=bid;SubmitPreparedBid();
        }
        void SubmitModelDecision(BidModelDecision decision) {
            if(WaitEstimationAfterRefresh())return;
            if(Has("p42845")){roundWork=false;return;}
            if(!Has("p42982"))throw new Exception("模型决策后未确认当前回合仍可出价，重新识别。");
            if(decision==null)throw new Exception("模型未返回决策，尚未出价。");
            if(decision.action=="withdraw"||decision.action=="insufficient") {
                Withdraw(decision.action=="withdraw"?"模型决定退出：报价机会不足":"模型决定退出：可比样本不足");
                return;
            }
            if(decision.action!="bid"||!decision.price.HasValue||decision.price.Value<=0||decision.price.Value>999999999)
                throw new Exception("模型返回无效报价，尚未出价。");
            preparedBid=decision.price.Value;
            SubmitPreparedBid();
        }
        void SubmitPreparedBid() {
            long bid=preparedBid.Value;Stage("第"+Round+"回合 · 自动输入报价");
            if(!Submit(bid)){RecoverRefreshInterruption(true);return;}
            LastBid=bid;roundBidUnverified=false;
            log("出价"+bid);Observe("bid_observed",modelControlled?"model_ui_transition":"legacy_ui_transition",bid);
            if(!modelControlled){nextBid=Pricing.AfterRound(config,Round,bid,bonus||many);log("下轮保留价"+((long)nextBid));}
            roundWork=false;preparedBid=null;Stage("第"+Round+"回合已出价 · 等待下一回合");
        }
        string[] GridHits(int firstY,int lastY){
            var found=new System.Collections.Generic.List<string>();
            var probe=game as IGridProbe;
            if(probe!=null)foreach(string id in LotSizeVision.FeatureIds){
                var p=probe.FindGridFeature(id,firstY,lastY);
                if(p.HasValue)found.Add(id+"@"+p.Value.X+","+p.Value.Y);
            }
            return found.ToArray();
        }
        GridScroll? ScrollGrid(IGridProbe probe,bool down,Action<GridScroll> sample=null) {
            const int maxBatches=8, wheelsPerBatch=4;
            for(int batch=0;batch<=maxBatches;batch++) {
                CheckRefreshBeforeInput();
                var position=probe.ReadGridScroll();
                if(position.HasValue) {
                    if(down?position.Value.AtBottom:position.Value.AtTop)return position;
                    if(sample!=null)sample(position.Value);
                }
                if(batch==maxBatches)break;
                for(int i=0;i<wheelsPerBatch;i++){Wheel(down?-2:2);game.Delay(15);}
                game.Delay(180);
            }
            return null;
        }
        LotSize ClassifyLot() {
            int top=LotSizeVision.Top,end=LotSizeVision.Bottom;
            var probe=game as IGridProbe;
            if(probe==null)throw new Exception("当前识别器无法检查藏品滚动位置。");
            game.Move(1621,495);
            var start=ScrollGrid(probe,false);
            if(!start.HasValue)throw new Exception("未确认藏品列表回到顶部，将重新检查。");
            Observe("many_before","before_scroll");
            var upper=GridHits(top,LotSizeVision.Row8-1);
            var lower=GridHits(LotSizeVision.Row8,end);
            Observe("many_scan_1","未滚动；第1–7行="+string.Join("|",upper)+"；第8行以下="+string.Join("|",lower));
            bool lowCandidate=upper.Length>0&&lower.Length==0;
            bool beyondFirstSeven=false;
            var bottom=ScrollGrid(probe,true,position=>{
                if(!lowCandidate||beyondFirstSeven||position.AtTop)return;
                var hits=GridHits(position.FirstRowAfterSeven(start.Value),end);
                beyondFirstSeven=hits.Length>0;
                if(beyondFirstSeven)Observe("many_middle_hit","下滑途中；第8行及以后="+string.Join("|",hits));
            });
            if(!bottom.HasValue) {
                Observe("many_scroll_failed","未确认滚动到底部");
                ScrollGrid(probe,false);
                throw new Exception("未确认藏品列表滚到底部，将重新检查。");
            }
            var first=GridHits(top,LotSizeVision.Row2-1);
            var afterFirst=GridHits(LotSizeVision.Row2,end);
            Observe("many_scan_2","确认到底("+bottom.Value.End+")；第1行="+string.Join("|",first)+"；第2行以下="+string.Join("|",afterFirst));
            if(!ScrollGrid(probe,false).HasValue)throw new Exception("藏品列表未能滚回顶部，将重新检查。");
            LotSize size=afterFirst.Length>0?LotSize.High
                :lowCandidate&&!beyondFirstSeven&&first.Length==0?LotSize.Low:LotSize.Medium;
            if(lowCandidate&&size!=LotSize.Low)
                log("藏品判断修正：顶部符合少档，下滑后符合"+LotSizeVision.Name(size)+"档。");
            return size;
        }
        bool BidAccepted() {
            if(game.ReadBidInput().Open)return false;
            if(Has("p38352")||Has("p42165")||Has("p42182")||Has("p42196"))return false;
            return Has("p42845")||!Has("p42982");
        }
        BidInputState WaitBidState(Func<BidInputState,bool> ready,int tries=5) {
            var state=game.ReadBidInput();for(int i=0;i<tries&&!ready(state);i++){game.Delay(100);state=game.ReadBidInput();}return state;
        }
        BidInputState WaitBidAmount(long expected) {
            Func<BidInputState,bool> ready=x=>x.Open&&x.Value==expected;
            var state=WaitBidState(ready);
            if(state.Open&&!state.Value.HasValue){
                var vision=game as IAuctionRecoveryVision;
                if(vision!=null){
                    var independent=vision.ReadBidInputSnapshot();
                    if(ready(independent)){log("独立截图已确认报价读回 "+expected);return independent;}
                }
                state=WaitBidState(ready,12);
                if(vision!=null&&state.Open&&!state.Value.HasValue){
                    var independent=vision.ReadBidInputSnapshot();
                    if(ready(independent)){log("独立截图已确认报价读回 "+expected);return independent;}
                }
                if(ready(state))log("报价画面延迟，刷新后已读回 "+expected);
            }
            return state;
        }
        void VerifyBidRound(){
            var vision=game as IAuctionRecoveryVision;
            if(recoverContinuously&&vision!=null&&vision.ReadRoundNumber()!=Round)
                throw new Exception("报价所处回合尚未确认，等待画面重新识别。");
        }
        bool Submit(long bid) {
            if(HandleRefreshPopup())return false;
            if(submitConfirmationIssued&&BidAccepted()){bidClosed=true;return true;}
            VerifyBidRound();
            var typed=resumeTypedBid?WaitBidAmount(bid):null;resumeTypedBid=false;
            if((typed==null||!typed.Open||typed.Value!=bid)&&!TypeBid(bid))return false;
            var full=WaitBidAmount(bid);
            if(HandleRefreshPopup())return false;
            if(!full.Open||full.Value!=bid)throw new Exception("完整报价校验未通过，暂不确认出价。");
            VerifyBidRound();
            Click(1320,962,1500);
            if(HandleRefreshPopup())return false;
            Click(1164,711,500);submitConfirmationIssued=true;
            for(int poll=0;poll<24;poll++){if(HandleRefreshPopup())return false;ObserveReveal();if(BidAccepted()){bidClosed=true;return true;}game.Delay(200);}
            Checkpoint("报价未响应");Observe("bid_unconfirmed","confirmation_not_observed",bid);
            throw new Exception("报价确认未生效，将重新核对当前画面。");
        }
        bool TypeBid(long bid) {
            // @43362-43393：打开游戏键盘，清空，然后按原坐标逐位输入 0-9。
            int[] xs={460,460,620,790,460,620,790,460,620,790};
            int[] ys={960,580,580,580,705,705,705,835,835,835};
            if(!game.ReadBidInput().Open){Click(1748,1008,100);game.Delay(1100);}
            var opened=WaitBidState(x=>x.Open);if(HandleRefreshPopup())return false;if(!opened.Open)throw new Exception("报价数字键盘未打开，重新定位出价入口。");
            Click(977,962,500);var cleared=WaitBidAmount(0);
            if(HandleRefreshPopup())return false;
            if(cleared.Open&&!cleared.Value.HasValue){
                Checkpoint("报价清空未读回");
                if(HandleRefreshPopup())return false;
                game.Delay(125);cleared=game.ReadBidInput();
                if(cleared.Open&&!cleared.Value.HasValue){
                    log("清空后的金额仍未读出，关闭报价键盘，重试本轮同一报价");
                    Click(1504,550,250);
                }
            }
            if(!cleared.Open||cleared.Value!=0)throw new Exception("清空结果未确认，尚未开始输入报价："+cleared.Detail);
            string number=bid.ToString(CultureInfo.InvariantCulture);long prefix=0;
            for(int i=0;i<number.Length;i++) {
                // @43472–43476：月卡遮挡时中止本回合，不继续输入或确认。
                if(HandleRefreshPopup())return false;
                if(!game.ReadBidInput().Open)throw new Exception("输入中报价键盘已关闭，等待重新识别当前回合。");
                int n=number[i]-'0';Click(xs[n],ys[n],190);prefix=prefix*10+n;
                var actual=WaitBidAmount(prefix);
                if(HandleRefreshPopup())return false;
                if(!actual.Open||actual.Value!=prefix){
                    Checkpoint("报价逐位不一致");
                    if(HandleRefreshPopup())return false;
                    if(actual.Open&&!actual.Value.HasValue){game.Delay(125);actual=game.ReadBidInput();}
                    if(!actual.Open||actual.Value!=prefix){
                        Observe("bid_unconfirmed","amount_readback_mismatch",bid);
                        throw new Exception("报价第"+(i+1)+"位读回不一致：期望 "+prefix+"，实读 "+actual.Value+"；"+actual.Detail);
                    }
                }
                log("报价输入校验："+(i+1)+"/"+number.Length+"，实读 "+actual.Value);
            }
            return true;
        }
        void Withdraw(string reason) {
            Stage("退出当前竞拍");log(reason);Observe("withdrawn",reason,LastBid==0?(long?)null:LastBid);
            // 原 @43176–43219 从 (69,984) 打开表情菜单开始，整段删除。
            Record("退出",null);inSession=false;pendingStart=false;ResetSession();
            for(int i=0;i<60;i++) {
                game.Delay(1000);if(Has("p43563")||Has("p42259"))break;
                Key(27);game.Delay(1000);Click(1160,710,100,3);
            }
            Navigate();
        }
        void Settle(){Retry("竞拍结算",SettleOnce,()=>game.Delay(600));}
        void FinishSettlement(){
            inSession=false;pendingStart=false;failedStarts=0;
            settlementOpened=false;settlementRecorded=false;settlementAccounted=false;
            settlementSalePrepared=false;settlementSaleSubmitted=false;settlementSaleSelected=false;
            settlementShotTaken=false;
            settlementValue=null;settlementFruitReward=null;settlementResult=null;ResetSession();
        }
        void WaitSettlementAnimation(string patternId,bool postDelay) {
            for(int i=0;i<16;i++) {
                if(Has(patternId))game.Delay(500);
                else {
                    if(postDelay)game.Delay(500);
                    break;
                }
            }
        }
        void CaptureSettlementScreenshots(long value) {
            if(!config.SaveScreenshots||settlementShotTaken)return;
            // 单次结算至多保存 1 张有效截图，优先级：超千万 > 拍得 > 果盘。
            if(value>=10000000&&config.SaveHighValueScreenshot) {
                WaitSettlementAnimation("p42886",false);
                game.Snapshot("hammer_10m");
                settlementShotTaken=true;
            } else if(settlementWon&&config.SaveWonScreenshot) {
                WaitSettlementAnimation("p42923",true);
                game.Snapshot("hammer_win");
                settlementShotTaken=true;
            } else if(config.SaveFruitScreenshot&&settlementFruitReward.HasValue&&settlementFruitReward.Value>1000000) {
                WaitSettlementAnimation("p42886",false);
                game.Snapshot("hammer_bonus");
                settlementShotTaken=true;
            }
        }
        void ConfirmFullSale(long? wallet){
            if(!fullSaleQuote.HasValue||!fullSaleWallet.HasValue||!wallet.HasValue
                ||wallet.Value-fullSaleWallet.Value!=fullSaleQuote.Value)return;
            warehouseSalePending=false;
            log("结算整仓已售出：到账 "+fullSaleQuote.Value+"，跳过仓库出售");
            fullSaleQuote=null;fullSaleWallet=null;
        }
        void CompleteWonSettlement(long value){
            if(!settlementSalePrepared){
                settlementSaleSelected=!million||value+1<config.SellBelow;
                if(settlementSaleSelected){
                    var before=Finance("settlement_sale_before","settlement");
                    if(!million){Click(1741,808,1000);Click(1641,808,1000);}
                    else Click(1836,808,1000);
                    var quote=Finance("settlement_sale_quote","settlement");
                    if(value>0&&quote.SaleQuote==value){
                        fullSaleQuote=value;
                        fullSaleWallet=quote.Wallet??before.Wallet;
                    }
                }
                settlementSalePrepared=true;
            }
            if(!settlementSaleSubmitted){
                Click(1722,883,2500);
                settlementSaleSubmitted=true;
                if(settlementSaleSelected)ConfirmFullSale(Finance("settlement_sale_after","settlement").Wallet);
            }
            Click(1751,1004,1500);
        }
        void OpenSettlement(Point entry) {
            log("结算 开始下一局");
            Click(entry.X,entry.Y,1500,2);
            settlementOpened=true;
        }
        void ResumeSettlementAfterRefresh() {
            var entry=game.Find("p42845");
            if(entry.HasValue)OpenSettlement(entry.Value);
        }
        void SettleOnce() {
            bool refreshed=HandleRefreshPopup();
            if(settlementRecorded&&Has("p42165")&&Has("p42259")){FinishSettlement();return;}
            Stage("识别结算与处理藏品");
            if(!inSession)BeginSession();
            if(!settlementOpened) {
                var p=Find("p42845");if(!p.HasValue)throw new Exception("结算入口暂未识别到，等待后重新定位。");
                if(Round>0)Observe("round_close","settlement_entry_detected");
                OpenSettlement(p.Value);
            } else if(refreshed&&!settlementValue.HasValue)ResumeSettlementAfterRefresh();
            if(!settlementValue.HasValue) {
                if(HandleRefreshPopup())ResumeSettlementAfterRefresh();
                var assessed=game.ReadEstimate();
                // The 05:00 prompt can arrive between checking the page and reading its value.
                if(HandleRefreshPopup()) {
                    ResumeSettlementAfterRefresh();
                    assessed=game.ReadEstimate();
                }
                if(!assessed.HasValue)throw new Exception("结算价值识别失败，等待后重读，暂不出售。");
                settlementWon=game.Find("p42905").HasValue;
                settlementValue=assessed;log("实际价值"+settlementValue.Value);
            }
            bool observedMatch=Round>0||admissionSession==Session;
            BookAdmission(null);
            var value=settlementValue;
            if(!settlementAccounted) {
                warehouseSalePending=settlementWon;
                if(settlementWon) {
                    if(takenOver||roundBidUnverified||(recoverContinuously&&LastBid==0)){
                        settlementResult=takenOver?"拍得_手动出价未知":"拍得_成交价未核实";
                        LastBid=0;settlementAccounted=true;
                        log(takenOver?"结算结果：拍得（手动出价未知）":"结算结果：拍得（成交价未核实）");
                        log("最终成交价未核实，本局暂未计入成交差价");
                    }
                    else {
                        if(LastBid==0)throw new Exception("未记录到本局出价，暂不计算结算，等待核对。");
                        long spread=value.Value-LastBid;TotalSpread+=spread;settlementResult="拍得";settlementAccounted=true;
                        log("结算结果：拍得");log("本局盈利"+spread+"总盈利"+TotalSpread);
                        BookProfit("成交差价",spread);
                    }
                } else {settlementResult="未拍得";settlementAccounted=true;log("结算结果：未拍得");}
            }
            if(!settlementRecorded){
                Record(settlementResult,value.Value);settlementRecorded=true;
                var result=Observe("settlement",settlementResult,LastBid==0?(long?)null:LastBid,value);
                settlementFruitReward=result.FruitReward;
                if(!settlementWon&&game is ICompetitionCapture&&(!recoverContinuously||observedMatch))BookProfit("果盘奖励",result.FruitReward);
                if(settlementWon&&LastBid==0&&(!recoverContinuously||observedMatch))BookProfit("成交差价",null);
            }
            CaptureSettlementScreenshots(value.Value);
            if(settlementWon)CompleteWonSettlement(value.Value);
            Click(1750,1010,1100,2);Click(1750,1010,1100,2);
            FinishSettlement();
        }
        void Record(string result,long? value) {
            if(string.IsNullOrEmpty(records))return;
            Directory.CreateDirectory(Path.GetDirectoryName(records));
            if(!File.Exists(records))File.AppendAllText(records,"时间,本次运行场次,回合,结果,最后出价,整仓价值,买卖差价_未扣费用\r\n",System.Text.Encoding.UTF8);
            string spread=result=="拍得"&&value.HasValue?(value.Value-LastBid).ToString():"";
            File.AppendAllText(records,string.Join(",",new[]{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),Session.ToString(),Round.ToString(),result,LastBid==0?"":LastBid.ToString(),value.HasValue?value.ToString():"",spread})+"\r\n",System.Text.Encoding.UTF8);
        }
    }
}
