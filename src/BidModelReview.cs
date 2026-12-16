using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Hammer {
    internal sealed class BidModelReview {
        internal const int TrainingThreshold=150, MinimumRecent=40, RecentWindow=60;

        internal sealed class Status {
            public int Training,RecentSettled,RecentLosses,RecentDecisions,Insufficient;
            public long RecentGross;
            public bool HasMoreTraining {get{return Training>=TrainingThreshold;}}
            public bool HasPoorResults {get{return RecentSettled>=MinimumRecent&&RecentGross<0&&RecentLosses>=5;}}
            public bool HasLowCoverage {get{return RecentDecisions>=MinimumRecent&&Insufficient*4>=RecentDecisions;}}
        }
        sealed class AuctionSample {
            public DateTime Date;
            public string AuctionId;
            public bool Trainable;
            public string ModelId;
            public long? Gross;
            public BidModelPreview[] Decisions;
        }
        sealed class RunCache {
            public long Length;
            public DateTime Modified;
            public AuctionSample[] Samples;
        }
        readonly string parent;
        readonly Dictionary<string,RunCache> runs=new Dictionary<string,RunCache>(StringComparer.OrdinalIgnoreCase);
        public BidModelReview(string root){parent=Path.Combine(root,"logs/competition-phase1");}

        internal Status Read(BidModelV2 model) {
            DateTime trainedBefore;
            if(!DateTime.TryParseExact(model.TrainedBefore,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out trainedBefore))
                throw new InvalidDataException("模型缺少训练数据截止日期");
            if(!Directory.Exists(parent))return new Status();
            var samples=new List<AuctionSample>();
            foreach(var directory in Directory.GetDirectories(parent).OrderBy(x=>x,StringComparer.Ordinal)) {
                // Also read the prior day because a run can continue through midnight.
                string name=Path.GetFileName(directory);
                if(name.Length>=8&&string.CompareOrdinal(name.Substring(0,8),trainedBefore.AddDays(-1).ToString("yyyyMMdd"))<0)continue;
                var file=new FileInfo(Path.Combine(directory,"observations.jsonl"));
                if(!file.Exists)continue;
                RunCache cached;
                if(!runs.TryGetValue(directory,out cached)||cached.Length!=file.Length||cached.Modified!=file.LastWriteTimeUtc) {
                    cached=new RunCache{Length=file.Length,Modified=file.LastWriteTimeUtc,Samples=ReadRun(directory)};
                    runs[directory]=cached;
                }
                samples.AddRange(cached.Samples.Where(s=>s.Date>=trainedBefore));
            }
            var ordered=samples.OrderByDescending(s=>s.Date).ToArray();
            var recent=ordered.Where(s=>s.Gross.HasValue&&s.ModelId==model.Id).Take(RecentWindow).ToArray();
            var decisions=ordered.SelectMany(s=>s.Decisions.Reverse())
                .Where(p=>p.model_id==model.Id).Take(RecentWindow).ToArray();
            return new Status{Training=ordered.Count(s=>s.Trainable&&!model.HasTrainingAuction(s.AuctionId)),RecentSettled=recent.Length,
                RecentGross=recent.Sum(s=>s.Gross.Value),RecentLosses=recent.Count(s=>s.Gross<0),
                RecentDecisions=decisions.Length,Insufficient=decisions.Count(d=>d.decision.action=="insufficient")};
        }

        static AuctionSample[] ReadRun(string directory) {
            var result=new List<AuctionSample>();
            foreach(var set in PhaseOneExport.ReadEvents(directory).Where(e=>!string.IsNullOrEmpty(e.auction_id)).GroupBy(e=>e.auction_id)){
                var opened=set.FirstOrDefault(e=>e.event_kind=="round_open");
                DateTimeOffset utc;
                if(opened==null||!DateTimeOffset.TryParse(opened.utc,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out utc))continue;
                var sample=new AuctionSample{AuctionId=set.Key,Date=utc.ToOffset(TimeSpan.FromHours(8)).DateTime,
                    Decisions=set.Where(e=>e.event_kind=="model_preview"&&e.model_preview!=null&&e.model_preview.mode=="control"
                            &&e.model_preview.decision!=null)
                        .GroupBy(e=>e.tool_round).Select(g=>g.Last().model_preview).ToArray()};
                result.Add(sample);
                var settlement=set.LastOrDefault(e=>e.event_kind=="settlement");
                if(settlement==null||!settlement.lot_value.HasValue||(settlement.reason!="拍得"&&settlement.reason!="未拍得"))continue;
                var finalRound=set.Where(e=>e.tool_round==settlement.tool_round&&e.event_id<settlement.event_id).ToArray();
                var own=finalRound.LastOrDefault(e=>e.event_kind=="bid_observed");
                if(own==null||own.own_bid.GetValueOrDefault()<=0||settlement.own_bid!=own.own_bid)continue;
                var estimates=finalRound.Where(e=>e.event_kind=="round_estimate"&&e.event_id<own.event_id&&e.round_estimate>0)
                    .Select(e=>e.round_estimate).Distinct().ToArray();
                sample.Trainable=estimates.Length==1&&HasExactOpponents(finalRound,own.own_bid.Value);
                var preview=finalRound.LastOrDefault(e=>e.event_kind=="model_preview"&&e.event_id<own.event_id&&e.model_preview!=null);
                if(preview==null||preview.model_preview.mode!="control"||own.reason!="model_ui_transition"
                    ||preview.model_preview.decision==null||preview.model_preview.decision.action!="bid"
                    ||preview.model_preview.decision.price!=own.own_bid)continue;
                sample.ModelId=preview.model_preview.model_id;
                sample.Gross=settlement.reason=="拍得"?settlement.lot_value.Value-own.own_bid.Value:0;
            }
            return result.ToArray();
        }

        static bool HasExactOpponents(PhaseOneEvent[] events,long ownBid) {
            var seats=events.Where(e=>e.own_seat_hint>=1&&e.own_seat_hint<=4).Select(e=>e.own_seat_hint.Value).Distinct().ToArray();
            if(seats.Length!=1||events.Any(e=>e.event_kind=="round_interrupted"))return false;
            int self=seats[0]-1;
            var reveals=events.Where(e=>e.event_kind=="round_reveal"&&e.reveal_ocr_candidates!=null&&e.reveal_ocr_candidates.Length==4).ToArray();
            for(int i=0;i<4;i++){
                var amounts=reveals.Where(e=>e.reveal_ocr_candidates[i].HasValue).Select(e=>e.reveal_ocr_candidates[i].Value).Distinct().ToArray();
                if(amounts.Length!=1||(i==self&&amounts[0]!=ownBid))return false;
            }
            return true;
        }
    }
}

