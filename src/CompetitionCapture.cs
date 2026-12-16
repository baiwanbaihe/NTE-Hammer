using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace Hammer {
    // This probe collects evidence only; it cannot accept a bid, choose a price, or drive input.
    public interface ICompetitionCapture {
        FinanceReading Observe(string kind,int session,int round,long? ownBid,long? lotValue,string reason);
        void PollReveal(int session,int round);
    }
    internal sealed class RevealTracker {
        int session,round;bool hasEvidence;
        readonly long?[] prior=new long?[4], emitted=new long?[4];
        readonly int[] nullStreak=new int[4];
        public long?[] Scan(int s,int r,long?[] samples) {
            bool first;var ready=Pending(s,r,samples,out first);
            if(first||ready!=null)Commit(ready);
            return ready;
        }
        public long?[] Scan(int s,int r,long?[] samples,out bool first) {
            var ready=Pending(s,r,samples,out first);
            if(first||ready!=null)Commit(ready);
            return ready;
        }
        public long?[] Pending(int s,int r,long?[] samples,out bool first) {
            if(session!=s||round!=r){session=s;round=r;Array.Clear(prior,0,4);Array.Clear(emitted,0,4);Array.Clear(nullStreak,0,4);hasEvidence=false;}
            first=false;
            if(!hasEvidence)foreach(var n in samples)if(n.HasValue){first=true;break;}
            var ready=new long?[4];bool changed=false;
            for(int i=0;i<4;i++) {
                var sample=samples[i];
                if(sample.HasValue) {
                    nullStreak[i]=0;
                    if(sample==prior[i]) {
                        ready[i]=sample;if(emitted[i]!=sample)changed=true;
                    }
                    prior[i]=sample;
                } else {
                    if(++nullStreak[i]>=2)prior[i]=null;
                }
            }
            return changed?ready:null;
        }
        public void Commit(long?[] ready) {
            hasEvidence=true;
            if(ready!=null)for(int i=0;i<4;i++)if(ready[i].HasValue)emitted[i]=ready[i];
        }
    }
    // Keep a short audit trail even if a later seat is visible but the exact OCR rejects it.
    internal sealed class RevealEvidenceWindow {
        int session,round,count;
        long start,last;
        public bool Due(int s,int r,long ms,bool visible) {
            if(session!=s||round!=r){session=s;round=r;count=0;start=last=-1;}
            if(!visible||count>=12)return false;
            return count==0||(ms-start<=5500&&ms-last>=500);
        }
        public void Saved(long ms){if(count++==0)start=ms;last=ms;}
    }

    public sealed class CompetitionCapture {
        readonly string root, runId;
        readonly bool saveEvidenceCrops;
        readonly TelemetryUploader telemetry;
        readonly string modelId;
        readonly List<object> events = new List<object>();
        readonly object captureGate = new object();
        string currentAuction;
        bool ended;
        // Only engine-defined categories may pass through. In particular run_end can
        // carry an exception containing a window title, user name or absolute path.
        static readonly HashSet<string> reasons = new HashSet<string> {
            "拍得","未拍得","拍得_手动出价未知","拍得_成交价未核实","少","中等","多",
            "completed","user_stopped_or_closed","two_matching_reads","two_consecutive_frames",
            "reveal_window_sample","first_visible_frame","model_ui_transition","legacy_ui_transition",
            "missing_exact_opponents","confirmation_not_observed","amount_readback_mismatch",
            "settlement_entry_detected","recovered_to_settlement","recovered_to_later_round",
            "recovered_to_lobby_or_navigation","recovered_from_settlement_to_auction","recovered_to_new_auction",
            "daily_refresh_popup","daily_refresh_returned_to_other_page","before_scroll","未确认滚动到底部",
            "模型决定退出：报价机会不足","模型决定退出：可比样本不足","跨天月卡打断，本回合停止出价，退出后重新进入大厅",
            "lobby","round","warehouse","settlement","round:1","round:2","round:3","round:4","round:5"
        };
        static string SafeReason(string kind, string reason) {
            if (reason == null || reasons.Contains(reason)) return reason;
            if (kind == "run_end") return "failed";
            if (kind == "many_scan_2") {
                var match = System.Text.RegularExpressions.Regex.Match(reason, @"^确认到底\([0-9]{1,4}\)");
                if (match.Success) return match.Value;
            }
            return null;
        }
        void Flush() {
            if (telemetry != null && events.Count > 0)
                telemetry.EnqueueAuction(runId, currentAuction, modelId, events);
            events.Clear();
        }
        internal void Finish() {
            lock (captureGate) {
                if (ended) return;
                if (sequence > 0) {
                    int session = 0;
                    if (currentAuction != null) Int32.TryParse(currentAuction.Substring(runId.Length+1), out session);
                    Record("run_end",session,0,null,null,"user_stopped_or_closed",null);
                } else {
                    ended = true;
                    if (telemetry != null) telemetry.EndCapture(this);
                }
            }
        }
        int sequence;
        public CompetitionCapture(string parent, bool saveEvidenceCrops=false, TelemetryUploader telemetry=null, string modelId=null) {
            this.saveEvidenceCrops=saveEvidenceCrops;
            this.telemetry=telemetry;
            this.modelId=modelId;
            runId=DateTime.Now.ToString("yyyyMMdd_HHmmss_fff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N");
            root=Path.Combine(parent,runId);
            if (telemetry != null) telemetry.BeginCapture(this);
        }
        public string DirectoryPath {get{return root;}}
        public static readonly Rectangle RoundTitle=new Rectangle(820,157,225,54);
        public static readonly Rectangle Deal=new Rectangle(115,462,320,112);
        public static readonly Rectangle DealBanner=new Rectangle(916,531,488,129);
        internal static readonly Rectangle SceneHint=new Rectangle(865,932,232,40);
        static readonly Color[] RankColors={Color.FromArgb(142,35,37),Color.FromArgb(158,92,31),Color.FromArgb(39,101,120),Color.FromArgb(41,120,39)};
        static int RankTint(Color sample){
            for(int i=0;i<RankColors.Length;i++) {
                Color target=RankColors[i];
                if(Math.Abs(sample.R-target.R)<=12&&Math.Abs(sample.G-target.G)<=12&&Math.Abs(sample.B-target.B)<=12)return i+1;
            }
            return 0;
        }
        internal static int[][] ReadRankHistory(Bitmap frame) {
            var columns=new int[5][];
            bool hasRank=false;
            for(int col=0;col<5;col++) {
                var ranks=new int[4];int seen=0;
                for(int seat=0;seat<4;seat++) {
                    var box=SeatStrip(seat);int x=box.X+78*col, y=box.Y;
                    int rank=RankTint(frame.GetPixel(x+18,y+10));
                    if(rank==0||rank!=RankTint(frame.GetPixel(x+49,y+10))||(seen&(1<<rank))!=0)break;
                    bool hasText=false;
                    for(int yy=5;yy<18&&!hasText;yy++)for(int xx=26;xx<42;xx++) {
                        var pixel=frame.GetPixel(x+xx,y+yy);
                        if(pixel.R>190&&pixel.G>190&&pixel.B>190){hasText=true;break;}
                    }
                    if(!hasText)break;
                    ranks[seat]=rank;seen|=1<<rank;
                }
                // A valid visible history column contains ranks 1–4 exactly once.
                if(seen==30){columns[col]=ranks;hasRank=true;}
            }
            return hasRank?columns:null;
        }
        // Each crop includes only the public amount/rank strip, not the seat's display name.
        public static Rectangle SeatStrip(int i){return new Rectangle(144,294+i*160,385,23);}
        public static Rectangle RevealStrip(int seat){return new Rectangle(206,241+seat*160,228,55);}
        public static long?[] ReadReveal(PixelFrame frame,BidInputTemplate template) {
            var values=new long?[4];
            // The same left hand region shows white K/M history or ranks at other times.
            // Only full-width gold amount glyphs, strict grouping and centered placement count here.
            if(template==null)return values;
            for(int i=0;i<values.Length;i++) {
                var rect=RevealStrip(i);
                bool ink=false;
                for(int y=rect.Top+12;y<rect.Bottom-7&&!ink;y+=3)
                    for(int x=rect.Left+16;x<rect.Right-9;x+=3)if(frame.RevealGold(x,y)){ink=true;break;}
                if(!ink)continue;
                var amount=BidInputVision.ReadDisplayedAmount(frame,template,rect,"揭价；",200);
                if(!amount.Empty)values[i]=amount.Value;
                if(!values[i].HasValue) {
                    // Re-read a slightly dimmer rendering with identical layout and confidence rules.
                    var dim=BidInputVision.ReadDisplayedAmount(frame,template,rect,"揭价（低亮度）；",175);
                    if(!dim.Empty)values[i]=dim.Value;
                } // null and an explicitly displayed zero differ.
            }
            return values;
        }
        static bool OwnMark(Bitmap image,int i) {
            int y=192+i*160;
            for(int x=153;x<164;x++) {
                Color c=image.GetPixel(x,y);
                if(c.R<205||c.G<60||c.G>177||c.B>85)return false;
            }
            return true;
        }
        internal static int? ReadOwnSeat(Bitmap frame){
            int? seat=null;
            for(int i=0;i<4;i++){
                if(!OwnMark(frame,i))continue;
                if(seat.HasValue)return null;
                seat=i+1;
            }
            return seat;
        }
        internal static int? ReadOwnSeat(PixelFrame frame){
            int? seat=null;
            for(int i=0;i<4;i++){
                if(!frame.OwnMark(i))continue;
                if(seat.HasValue)return null;
                seat=i+1;
            }
            return seat;
        }
        void Crop(Bitmap frame,Rectangle rect,string target){
            if(!saveEvidenceCrops)return;
            using(var image=frame.Clone(rect,PixelFormat.Format32bppArgb))image.Save(target,ImageFormat.Png);
        }
        internal void RecordReveal(int session,int round,PixelFrame frame,long?[] ready,bool periodic=false) {
            string reason=ready!=null?"two_consecutive_frames":(periodic?"reveal_window_sample":"first_visible_frame");
            if(!saveEvidenceCrops) {
                Record("round_reveal",session,round,null,null,reason,null,ready,null,null,ReadOwnSeat(frame));
                return;
            }
            // Bitmap.Clone on a locked capture preserves the shared GDI+ access state.
            // Copy the bytes from the active lock into an independent bitmap before cropping.
            using(var evidence=frame.CopyPixels())
                Record("round_reveal",session,round,null,null,reason,evidence,ready);
        }
        public FinanceReading Record(string kind,int session,int round,long? ownBid,long? lotValue,string reason,Bitmap frame,long?[] reveal=null,PatternLibrary vision=null,object modelPreview=null,int? ownSeatOverride=null) {
            // The shutdown fallback and the game thread must never flush the same run twice.
            lock (captureGate) {
                if (ended) return new FinanceReading();
                return RecordCore(kind,session,round,ownBid,lotValue,reason,frame,reveal,vision,modelPreview,ownSeatOverride);
            }
        }
        FinanceReading RecordCore(string kind,int session,int round,long? ownBid,long? lotValue,string reason,Bitmap frame,long?[] reveal,PatternLibrary vision,object modelPreview,int? ownSeatOverride) {
            if(frame!=null&&(frame.Width!=1920||frame.Height!=1080))throw new ArgumentException("Evidence requires 1920x1080");
            if(saveEvidenceCrops)Directory.CreateDirectory(root);
            string auction=session>0?runId+":"+session:null;
            if(auction!=currentAuction){Flush();currentAuction=auction;}
            int id=++sequence;
            string evidence=null;int? ownSeat=ownSeatOverride;int[][] rankHistory=null;
            long? balance=null,feeQuote=null,inventory=null,saleQuote=null,dealPrice=null,fruitReward=null;
            string financeScene=null;
            if(frame!=null&&(kind.StartsWith("finance_")||kind.StartsWith("many_"))){
                string folder=root;
                if(saveEvidenceCrops){evidence=id.ToString("D5");folder=Path.Combine(root,evidence);Directory.CreateDirectory(folder);}
                if(kind.StartsWith("many_")){
                    Crop(frame,FinanceVision.Grid,Path.Combine(folder,"grid.png"));
                } else if(kind=="finance_fee_prompt"){
                    Crop(frame,FinanceVision.EntryPrompt,Path.Combine(folder,"fee-prompt.png"));
                    if(vision!=null)feeQuote=FinanceVision.MatchEntryQuote(frame,vision.Finance);
                } else {
                    financeScene=SafeReason(kind,reason);
                    if(financeScene!=null)financeScene=financeScene.Split(':')[0];
                    var wallet=FinanceVision.Wallet(financeScene);
                    if(wallet.HasValue) {
                        Crop(frame,wallet.Value,Path.Combine(folder,"wallet.png"));
                        if(financeScene=="warehouse"){
                            Crop(frame,FinanceVision.StockValue,Path.Combine(folder,"stock-value.png"));
                            Crop(frame,new Rectangle(1260,258,588,578),Path.Combine(folder,"warehouse-visible.png"));
                        }
                        if(kind=="finance_settlement_sale_quote")Crop(frame,FinanceVision.SettlementSaleValue,Path.Combine(folder,"sale-value.png"));
                        if(vision!=null&&FinanceVision.ScreenMatches(frame,financeScene,vision)){
                            using(var crop=frame.Clone(wallet.Value,PixelFormat.Format32bppArgb))balance=FinanceVision.ReadWallet(crop,vision.Finance);
                            if(financeScene=="warehouse")inventory=FinanceVision.ReadStock(frame,vision.Glyphs);
                            if(kind=="finance_settlement_sale_quote"){
                                var area=FinanceVision.SettlementSaleValue;
                                using(var crop=frame.Clone(area,PixelFormat.Format32bppArgb))saleQuote=FinanceVision.ReadWallet(crop,vision.Finance);
                            }
                        }
                    }
                }
            }
            if(frame!=null&&(kind=="round_open"||kind=="model_rank_refresh"||kind=="settlement"||kind=="round_reveal"||kind=="round_close")) {
                string folder=root;
                if(saveEvidenceCrops){evidence=id.ToString("D5");folder=Path.Combine(root,evidence);Directory.CreateDirectory(folder);}
                if(kind=="round_open"||kind=="model_rank_refresh"||kind=="round_reveal"||kind=="round_close") {
                    Crop(frame,RoundTitle,Path.Combine(folder,"round-title.png"));
                    for(int i=0;i<4;i++) {
                        Crop(frame,kind=="round_reveal"?RevealStrip(i):SeatStrip(i),Path.Combine(folder,"seat-"+(i+1)+".png"));
                    }
                    ownSeat=ReadOwnSeat(frame);
                    if(kind=="round_open"||kind=="model_rank_refresh"||kind=="round_close") {
                        rankHistory=ReadRankHistory(frame);
                        Crop(frame,SceneHint,Path.Combine(folder,"scene-hint.png"));
                    }
                    if(kind=="round_close") {
                        Crop(frame,DealBanner,Path.Combine(folder,"deal-banner.png"));
                        for(int i=0;i<4;i++)Crop(frame,RevealStrip(i),Path.Combine(folder,"reveal-seat-"+(i+1)+".png"));
                    }
                } else {
                    using(var deal=frame.Clone(Deal,PixelFormat.Format32bppArgb)){
                        if(saveEvidenceCrops)deal.Save(Path.Combine(folder,"deal.png"),ImageFormat.Png);
                        if(vision!=null)dealPrice=PhaseOneExport.ReadDealCrop(deal,vision.BidInput);
                    }
                    if(reason=="未拍得"){
                        using(var reward=frame.Clone(FinanceVision.SettlementReward,PixelFormat.Format32bppArgb)){
                            if(saveEvidenceCrops)reward.Save(Path.Combine(folder,"reward.png"),ImageFormat.Png);
                            if(vision!=null)fruitReward=FinanceVision.ReadFruitReward(reward,vision.BidInput,dealPrice,lotValue);
                        }
                    }
                }
            }
            var entry=new {
                schema=1,utc=DateTime.UtcNow.ToString("O"),build=AppPaths.AppVersion,run_id=runId,
                auction_id=auction,event_id=id,event_kind=kind,tool_round=round,
                own_seat_hint=ownSeat,own_bid=ownBid,lot_value=kind=="round_estimate"?null:lotValue,reason=SafeReason(kind,reason),evidence=telemetry==null?evidence:null,
                round_estimate=kind=="round_estimate"?lotValue:null,model_preview=modelPreview as BidModelPreview,
                public_bids=(object)null,deal_price=dealPrice,reveal_ocr_candidates=reveal,rank_history_candidates=rankHistory,finance_scene=financeScene,asset_balance=balance,entry_fee_quote=feeQuote,stock_value=inventory,sale_quote=saleQuote,fruit_reward=fruitReward
            };
            if(telemetry!=null) {
                events.Add(entry);
                if(kind=="settlement" || kind=="withdrawn" || kind=="run_end" || events.Count>=256)Flush();
            }
            if(kind=="run_end") {
                ended=true;
                if(telemetry!=null)telemetry.EndCapture(this);
            }
            if(saveEvidenceCrops)File.AppendAllText(Path.Combine(root,"observations.jsonl"),Settings.Json.Serialize(entry)+Environment.NewLine,new UTF8Encoding(false));
            return new FinanceReading{Wallet=balance,EntryFee=feeQuote,DealPrice=dealPrice,FruitReward=fruitReward,SaleQuote=saleQuote};
        }
    }
}
