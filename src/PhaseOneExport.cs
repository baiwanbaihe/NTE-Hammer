using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Hammer {
    internal sealed class PhaseOneEvent {
        public string utc,auction_id,event_kind,reason,evidence;
        public int event_id,tool_round;
        public int? own_seat_hint;
        public long? own_bid,lot_value,deal_price,round_estimate,asset_balance,entry_fee_quote,stock_value,sale_quote,fruit_reward;
        public long?[] reveal_ocr_candidates;
        public int[][] rank_history_candidates;
        public BidModelPreview model_preview;
    }

    internal static class PhaseOneExport {
        static readonly Encoding CsvEncoding=new UTF8Encoding(true);
        static readonly JavaScriptSerializer Serializer=new JavaScriptSerializer();
        static string Cell(object x) {
            if(x==null)return "";
            string s=Convert.ToString(x,CultureInfo.InvariantCulture);
            if(s.Length>0&&(s[0]=='='||s[0]=='+'||s[0]=='@'||(s[0]=='-'&&!(x is IFormattable))))s="'"+s;
            return s.IndexOfAny(new[]{',','"','\r','\n'})>=0?"\""+s.Replace("\"","\"\"")+"\"":s;
        }
        static void WriteCsv(string run,string name,IEnumerable<object[]> rows) {
            string file=Path.Combine(run,name),tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllLines(tmp,rows.Select(r=>string.Join(",",r.Select(Cell).ToArray())),CsvEncoding);
            if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
        }
        static string Evidence(PhaseOneEvent e,string name){
            return e==null||e.evidence==null?"":Path.Combine(e.evidence,name);
        }
        static bool IsEvidence(string value) {
            if(string.IsNullOrEmpty(value)||value.Length<5||value.Length>10)return false;
            return value.All(c=>c>='0'&&c<='9');
        }
        static Bitmap OpenCrop(string run,PhaseOneEvent e,string name,Size size) {
            if(e==null||!IsEvidence(e.evidence))return null;
            string path=Path.Combine(run,e.evidence,name);
            if(!File.Exists(path))return null;
            try {
                using(var bitmap=new Bitmap(path)){
                    if(bitmap.Size!=size)return null;
                    return bitmap.Clone(new Rectangle(Point.Empty,size),PixelFormat.Format32bppArgb);
                }
            }catch(ArgumentException){return null;}
        }
        internal static long? Deal(string run,PhaseOneEvent e,BidInputTemplate template) {
            if(template==null)return null;
            using(var bitmap=OpenCrop(run,e,"deal.png",CompetitionCapture.Deal.Size)) {
                if(bitmap==null)return null;
                // This crop is collected only after the engine has opened a settlement result.
                return ReadDealCrop(bitmap,template);
            }
        }
        internal static long? ReadDealCrop(Bitmap bitmap,BidInputTemplate template){
            if(template==null||bitmap.Size!=CompetitionCapture.Deal.Size)return null;
            using(var frame=new PixelFrame(new Bitmap(bitmap))){
                var value=BidInputVision.ReadDisplayedAmount(frame,template,new Rectangle(0,57,285,51),"结算成交价；",settled:true);
                return !value.Empty&&value.Value>0?value.Value:null;
            }
        }
        static int[][] History(string run,PhaseOneEvent e) {
            if(e.rank_history_candidates!=null)return e.rank_history_candidates;
            using(var canvas=new Bitmap(1920,1080,PixelFormat.Format32bppArgb)){
                using(var graphic=Graphics.FromImage(canvas))
                    for(int seat=0;seat<4;seat++){
                        var area=CompetitionCapture.SeatStrip(seat);
                        using(var crop=OpenCrop(run,e,"seat-"+(seat+1)+".png",area.Size)){
                            if(crop==null)return null;
                            graphic.DrawImageUnscaled(crop,area.Location);
                        }
                    }
                return CompetitionCapture.ReadRankHistory(canvas);
            }
        }
        static long? ReadSeat(string run,PhaseOneEvent e,int seat,BidInputTemplate template) {
            if(template==null)return null;
            using(var bitmap=OpenCrop(run,e,"seat-"+(seat+1)+".png",CompetitionCapture.RevealStrip(seat).Size)){
                if(bitmap==null)return null;
                using(var frame=new PixelFrame(new Bitmap(bitmap))){
                    var rect=new Rectangle(Point.Empty,bitmap.Size);
                    var value=BidInputVision.ReadDisplayedAmount(frame,template,rect,"揭价；",200);
                    if(!value.Empty&&value.Value.HasValue)return value.Value;
                    var dim=BidInputVision.ReadDisplayedAmount(frame,template,rect,"揭价；",175);
                    return !dim.Empty?dim.Value:null;
                }
            }
        }
        static int OwnSeat(IEnumerable<PhaseOneEvent> row) {
            var marked=row.Where(x=>x.own_seat_hint.HasValue&&x.own_seat_hint.Value>=1&&x.own_seat_hint.Value<=4)
                          .Select(x=>x.own_seat_hint.Value).Distinct().ToArray();
            return marked.Length==1?marked[0]:0;
        }
        internal static List<PhaseOneEvent> ReadEvents(string run) {
            var rows=new List<PhaseOneEvent>();
            var file=Path.Combine(run,"observations.jsonl");
            if(!File.Exists(file))return rows;
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(stream,Encoding.UTF8,true)){
                string next=reader.ReadLine();
                while(next!=null){
                    string line=next;next=reader.ReadLine();
                    if(string.IsNullOrWhiteSpace(line))continue;
                    try{var data=Serializer.Deserialize<PhaseOneEvent>(line);if(data!=null)rows.Add(data);}
                    catch(ArgumentException){if(next!=null)throw;}
                    catch(InvalidOperationException){if(next!=null)throw;}
                }
            }
            return rows;
        }
        internal static void Export(string run,BidInputTemplate template) {
            var events=ReadEvents(run);
            if(events.Count==0)return;
            var deals=new List<object[]>{new object[]{"场次ID","结束工具回合","结果","最后一次记录的我方报价","最终成交价","整仓价值","成交价来源","停止或退出原因","UTC","证据"}};
            var prices=new List<object[]>{new object[]{"场次ID","工具回合","座位","是否我方","完整揭价","我方报价日志","金额状态","是否有报价异常","流程中断原因","UTC","证据"}};
            var ranks=new List<object[]>{new object[]{"场次ID","历史栏列号","座位","是否我方","名次","状态","看到该列时的工具回合","证据"}};
            var cash=new List<object[]>{new object[]{"场次ID","结算状态","实际拍下支付","支付来源","入场费提示","进场资产差","确认入场费","入场费状态",
                "仪器补货实支","仪器使用动作次数","回合和仪器原编号","仪器使用时钱包扣款","仓库出售到账","仓库余额变动",
                "结算出售窗口余额变化_未归因","出售前全仓估值","剩余全仓估值","仓库记录状态","结算出售价值提示","结算直接出售到账","果盘奖励"}};
            var checks=new List<object[]>{new object[]{"场次ID","工具回合","确认结果","滚动前证据","扫描1","扫描1证据","扫描2","扫描2证据","采用预设出价"}};
            var previews=new List<object[]>{new object[]{"场次ID","工具回合","模型版本","策略","预测UTC","藏品档位","当前估价",
                "上轮我方实报价","上轮对手最高报价","前两轮对手最高报价","上轮我方名次","模型动作","模型建议价","估计获胜概率",
                "估计亏损概率","本轮我方实报价","是否结算轮","结算结果","成交价","整仓价值","运行方式","决策意图","回合倍率","上轮对手价参考落槌门槛","预计对手倍率出价概率","预计对手先落槌概率","预计进入下一轮概率","三席公式预测最高价","可阻止直接落槌的最高对手价","见顶判断参考报价","同席位前两轮报价","开场时段","当轮使用仪器","第二轮保护价"}};
            foreach(var auction in events.Where(x=>!string.IsNullOrEmpty(x.auction_id)).GroupBy(x=>x.auction_id)){
                // Match prep can exist even if the user stops before a game begins; keep it in cash, not auction outcome.
                if(!auction.Any(x=>!x.event_kind.StartsWith("finance_"))) {
                    cash.Add(FinanceExport.MakeRow(auction.Key,auction,null,null));continue;
                }
                var settlement=auction.LastOrDefault(x=>x.event_kind=="settlement");
                var withdraw=auction.LastOrDefault(x=>x.event_kind=="withdrawn");
                var ending=auction.LastOrDefault(x=>x.event_kind=="run_end");
                var last=settlement??withdraw??ending??auction.Last();
                long? final=Deal(run,settlement,template);
                cash.Add(FinanceExport.MakeRow(auction.Key,auction,settlement,final));
                foreach(var c in auction.Where(x=>x.event_kind.StartsWith("many_")).GroupBy(x=>x.tool_round)){
                    var before=c.LastOrDefault(x=>x.event_kind=="many_before");
                    var a=c.LastOrDefault(x=>x.event_kind=="many_scan_1");
                    var b=c.LastOrDefault(x=>x.event_kind=="many_scan_2");
                    var result=c.LastOrDefault(x=>x.event_kind=="many_result");
                    checks.Add(new object[]{auction.Key,c.Key,result==null?"未完成":result.reason,Evidence(before,"grid.png"),
                        a==null?null:a.reason,Evidence(a,"grid.png"),b==null?null:b.reason,Evidence(b,"grid.png"),result==null?null:result.own_bid});
                }
                var lastOwn=auction.LastOrDefault(x=>x.event_kind=="bid_observed");
                string reason=withdraw!=null?withdraw.reason:(settlement==null&&ending!=null?ending.reason:null);
                deals.Add(new object[]{auction.Key,settlement!=null?settlement.tool_round:auction.Max(x=>x.tool_round),
                    settlement!=null?settlement.reason:(withdraw!=null?"退出":"未录得结算"),
                    settlement!=null?settlement.own_bid:(lastOwn==null?null:lastOwn.own_bid),
                    final,settlement==null?null:settlement.lot_value,final.HasValue?"结算画面OCR":"未识别",reason,last.utc,Evidence(settlement,"deal.png")});
                int player=OwnSeat(auction);
                var history=new Dictionary<int,List<PhaseOneEvent>>();
                var historyRanks=new Dictionary<int,List<int[]>>();
                foreach(var e in auction.Where(x=>x.event_kind=="round_open"||x.event_kind=="round_close")){
                    var cols=History(run,e);
                    if(cols==null)continue;
                    for(int c=0;c<cols.Length&&c<5;c++) {
                        if(cols[c]==null||cols[c].Length!=4||!cols[c].OrderBy(n=>n).SequenceEqual(new[]{1,2,3,4}))continue;
                        if(!history.ContainsKey(c)){history.Add(c,new List<PhaseOneEvent>());historyRanks.Add(c,new List<int[]>());}
                        history[c].Add(e);historyRanks[c].Add(cols[c]);
                    }
                }
                foreach(var col in historyRanks.Keys.OrderBy(n=>n)) {
                    bool agrees=historyRanks[col].All(x=>x.SequenceEqual(historyRanks[col][0]));
                    var first=history[col][0];
                    for(int seat=0;seat<4;seat++)
                        ranks.Add(new object[]{auction.Key,col+1,seat+1,player==0?"":(player==seat+1?"是":"否"),
                            agrees?(object)historyRanks[col][0][seat]:null,agrees?"仅名次":"记录冲突",first.tool_round,Evidence(first,"seat-"+(seat+1)+".png")});
                }

                foreach(var round in auction.Where(x=>x.tool_round>0).GroupBy(x=>x.tool_round).OrderBy(g=>g.Key)){
                    var reveal=round.Where(x=>x.event_kind=="round_reveal"&&IsEvidence(x.evidence)).ToArray();
                    var own=round.LastOrDefault(x=>x.event_kind=="bid_observed");
                    var preview=round.LastOrDefault(x=>x.event_kind=="model_preview"&&x.model_preview!=null
                        &&x.model_preview.input!=null&&x.model_preview.decision!=null&&(own==null||x.event_id<own.event_id));
                    if(preview!=null){
                        var p=preview.model_preview;
                        var state=p.input;var decision=p.decision;
                        bool terminal=settlement!=null&&settlement.tool_round==round.Key;
                        previews.Add(new object[]{auction.Key,round.Key,p.model_id,p.policy,preview.utc,state.tier,state.estimate,
                            state.previous_own,state.previous_rival,state.earlier_rival,state.previous_rank,decision.action,decision.price,
                            decision.estimated_win,decision.estimated_loss,own==null?null:own.own_bid,terminal?"是":"否",
                            terminal?settlement.reason:null,terminal?final:null,terminal?settlement.lot_value:null,p.mode=="control"?"模型接管":"旁路记录",
                            decision.stance,decision.round_multiplier,decision.previous_close_target,decision.estimated_counter_attempt,
                            decision.estimated_rival_close,decision.estimated_continue,decision.patterned_rival_forecast,decision.blocked_rival_ceiling,
                            state.rival_budget_candidate,state.rival_budget_previous,
                            state.market_period=="night"?"夜间":state.market_period=="day"?"白天":null,
                            state.instrument_used.HasValue?(state.instrument_used.Value?"是":"否"):null,decision.round_two_floor});
                    }
                    var opened=round.FirstOrDefault(x=>x.event_kind=="round_open");
                    var close=round.LastOrDefault(x=>x.event_kind=="round_close");
                    var interruption=round.LastOrDefault(x=>x.event_kind=="run_end"&&x.reason!=null&&x.reason.StartsWith("failed:"))
                        ??round.LastOrDefault(x=>x.event_kind=="round_interrupted");
                    for(int seat=0;seat<4;seat++){
                        string name="seat-"+(seat+1)+".png";
                        var candidates=reveal.Where(e=>e.reveal_ocr_candidates!=null&&e.reveal_ocr_candidates.Length==4
                            &&e.reveal_ocr_candidates[seat].HasValue&&File.Exists(Path.Combine(run,e.evidence,name))).ToArray();
                        var exact=candidates.Select(x=>x.reveal_ocr_candidates[seat].Value).Distinct().ToArray();
                        long? price=exact.Length==1?(long?)exact[0]:null;
                        PhaseOneEvent proof=candidates.FirstOrDefault();
                        bool recovered=false,conflict=exact.Length>1;
                        if(exact.Length==0&&reveal.Length>=2){
                            var readings=reveal.Select(e=>new {e,value=ReadSeat(run,e,seat,template)}).Where(x=>x.value.HasValue).ToArray();
                            var groups=readings.GroupBy(x=>x.value.Value).ToArray();
                            // Different visible amounts are an ambiguity, even if one looks more likely.
                            if(groups.Length==1&&groups[0].Select(x=>x.e.evidence).Distinct().Count()>=2){
                                price=groups[0].Key;proof=groups[0].First().e;recovered=true;
                            } else conflict=groups.Length>1;
                        }
                        if(price.HasValue&&player==seat+1&&own!=null&&own.own_bid.HasValue&&own.own_bid.Value!=price.Value) {
                            price=null;conflict=true;
                        }
                        string status=conflict?"读数冲突":(price.HasValue?(recovered?"截图双帧复读":"揭价双帧识别"):
                            (reveal.Length>0?"无可靠读数":(history.Count>0?"本场有隐藏名次栏；无完整揭价":"未见完整揭价")));
                        string source=proof!=null?Evidence(proof,name):
                            (close!=null?Evidence(close,"reveal-"+name):Evidence(opened,name));
                        prices.Add(new object[]{auction.Key,round.Key,seat+1,player==0?"":(player==seat+1?"是":"否"),price,
                            player==seat+1&&own!=null?own.own_bid:null,status,round.Any(x=>x.event_kind=="bid_unconfirmed")?"是":"否",
                            interruption==null?null:interruption.reason,(proof??opened??round.First()).utc,source});
                    }
                }
            }
            WriteCsv(run,"01_场次结算.csv",deals);
            WriteCsv(run,"02_逐轮完整报价.csv",prices);
            WriteCsv(run,"03_公开名次.csv",ranks);
            WriteCsv(run,"04_实际收支.csv",cash);
            WriteCsv(run,"05_藏品多判断.csv",checks);
            if(previews.Count>1)WriteCsv(run,"06_模型建议.csv",previews);
        }
        internal static int ExportAll(string parent,BidInputTemplate template,Action<string> error) {
            int count=0;
            if(!Directory.Exists(parent))return count;
            foreach(string run in Directory.GetDirectories(parent).OrderBy(x=>x)){
                if(!File.Exists(Path.Combine(run,"observations.jsonl")))continue;
                try{Export(run,template);count++;}
                catch(Exception ex){error(Path.GetFileName(run)+"："+ex.Message);}
            }
            return count;
        }
    }
}
