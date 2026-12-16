using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace Hammer {
    internal interface IBidModelObserver {
        BidModelDecision PreviewBid(int session,int round,long estimate,LotSize tier);
    }

    internal class BidModelInput {
        public int number;
        public long? estimate,previous_rival,earlier_rival,previous_own,previous_estimate;
        public int? previous_rank;
        public long? patterned_rival_forecast,rival_budget_candidate,rival_budget_previous;
        public string tier,market_period;
        public bool? instrument_used;
    }

    internal sealed class BidModelDecision {
        public string action, reason, stance, direction;
        public long? price, value_p25, value_p50, value_mean, model_bid_ceiling;
        public double? effective_examples, estimated_win, estimated_loss;
        public double? round_multiplier,estimated_counter_attempt,estimated_rival_close,estimated_continue;
        public long? previous_close_target,patterned_rival_forecast,blocked_rival_ceiling,round_two_floor;
    }

    internal sealed class BidModelPreview {
        public string model_id,policy,trained_before,mode;
        public BidModelInput input;
        public BidModelDecision decision;
    }

    internal sealed class BidModelV2 {
        const long MaxBid=999999999;
        const long HighValueEstimate=10000000, HighValueOpeningBid=5000000, HighValueBidUnit=10000;
        const int BlindFinalBidPercent=60, HighValueCapPercent=75;
        public const string RelativePath="data/bid-model-v2.json";
        public readonly string Id,Policy,TrainedBefore;
#if NATIVE_CORE
        readonly bool nativeBacked;
        BidModelV2(bool useNative) {
            nativeBacked = useNative;
            NativeCore.GetMeta(out Id, out Policy, out TrainedBefore);
        }
        static readonly Lazy<BidModelV2> embedded = new Lazy<BidModelV2>(() => new BidModelV2(true));
#endif
#if PUBLIC_RELEASE
        public bool HasTrainingAuction(string auctionId) { return false; }
        public static BidModelV2 LoadDefault(string root) { return embedded.Value; }
        public static BidModelV2 LoadCached(string path) { return embedded.Value; }
        public static BidModelV2 Load(string path) { return embedded.Value; }
        static int EarlyMultiplier(int round) {
            switch(round){case 1:return 20;case 2:return 16;case 3:return 13;case 4:return 11;default:return 0;}
        }
        static long HighValueCap(long estimate) {
            return Math.Min(MaxBid,estimate*HighValueCapPercent/100)/HighValueBidUnit*HighValueBidUnit;
        }
        static long HighValueBlockTarget(long estimate,int multiplier){return (estimate*10+multiplier-1)/multiplier;}
        static long RoundUpToBidUnit(long amount){return (amount+HighValueBidUnit-1)/HighValueBidUnit*HighValueBidUnit;}
        internal static bool WasHighValueBlock(int round,long? estimate,long? submitted) {
            if(round<2||round>4||estimate.GetValueOrDefault()<HighValueEstimate||!submitted.HasValue)return false;
            long value=estimate.Value;
            return submitted.Value==Math.Min(HighValueCap(value),RoundUpToBidUnit(HighValueBlockTarget(value,EarlyMultiplier(round))));
        }
        public bool NeedsRankFallback(BidModelInput input) {
            return input.number>1&&input.number<=5&&!input.previous_rival.HasValue&&!input.previous_rank.HasValue;
        }
        public BidModelDecision Decide(BidModelInput input) {
            return NativeCore.Decide(input);
        }
#else
        sealed class ModelFile {
            public int version;
            public bool round_aware,market_aware,round_two_guard;
            public string policy,trained_before;
            public Example[] examples;
            public string[] trained_auctions;
            public Dictionary<string,long[]> style_steps,style_motifs,style_tail_edits;
        }
        sealed class Example:BidModelInput {
            public long? rival,value,rival_second,next_close_price;
            public double sample_weight=1.0;
        }
        sealed class Features {
            public double? Estimate,EstimateChange,Rival,RivalChange,Own;
            public int? Rank;
            public string Tier,MarketPeriod;
            public Features(BidModelInput input,bool marketAware) {
                Estimate=LogAmount(input.estimate);
                if(!marketAware||input.number==3||input.instrument_used==true)
                    EstimateChange=Estimate-LogAmount(input.previous_estimate);
                MarketPeriod=marketAware?input.market_period:null;
                Rival=LogAmount(input.previous_rival);
                RivalChange=Rival-LogAmount(input.earlier_rival);
                Own=LogAmount(input.previous_own);
                Rank=input.previous_rank;
                Tier=input.tier;
            }
        }
        sealed class CandidateExample {
            public Example Example;
            public Features Features;
        }
        sealed class Scenario {
            public long Rival,Value,Second;
            public double Weight,Carry,Distance;
            public long? NextPrice;
            public bool Counter;
        }
        sealed class Offer {
            public long Price;
            public double Score,Win,Loss,RivalWin,Continues,Now,Later,Margin,WinSquaredWeights;
        }
        readonly ILookup<int,CandidateExample> examples;
        readonly double penalty,capFraction;
        readonly bool roundAware,marketAware,roundTwoGuard;
        readonly Dictionary<string,long[]> styleSteps,styleMotifs,styleTailEdits;
        readonly HashSet<long> familiarTails;
        readonly HashSet<string> trainedAuctions;
        public bool HasTrainingAuction(string auctionId){return trainedAuctions.Contains(auctionId);}
        BidModelV2(ModelFile file,string id) {
            Id=id;Policy=file.policy;TrainedBefore=file.trained_before;roundAware=file.round_aware;
            marketAware=file.market_aware;roundTwoGuard=file.round_two_guard;
            styleSteps=file.style_steps??new Dictionary<string,long[]>();
            styleMotifs=file.style_motifs??new Dictionary<string,long[]>();
            styleTailEdits=file.style_tail_edits??new Dictionary<string,long[]>();
            familiarTails=new HashSet<long>(styleTailEdits.Values.Where(tails=>tails!=null).SelectMany(tails=>tails));
            trainedAuctions=new HashSet<string>(file.trained_auctions??new string[0],StringComparer.Ordinal);
            switch(Policy) {
                case "balanced":penalty=1.0;capFraction=1.0;break;
                case "loss_averse":penalty=2.0;capFraction=0.7;break;
                case "capital_preserving":penalty=3.5;capFraction=0.5;break;
                default:throw new InvalidDataException("未知出价模型策略");
            }
            examples=file.examples.Where(row=>row.estimate.GetValueOrDefault()>0&&row.rival.HasValue&&row.value.HasValue)
                .Select(row=>new CandidateExample{Example=row,Features=new Features(row,marketAware)}).ToLookup(row=>row.Example.number);
        }
        static readonly object cacheLock=new object();
        static string cachedPath;
        static long cachedLength;
        static DateTime cachedModified;
        static BidModelV2 cachedModel;
#if !NATIVE_CORE
        static readonly Lazy<BidModelV2> embedded = new Lazy<BidModelV2>(() => Parse(
            System.Text.Encoding.UTF8.GetBytes(EmbeddedAssets.ReadGzipText(null, null, "Hammer.Assets.bid-model-v2.json.gz"))));
#endif
        public static BidModelV2 LoadDefault(string root) {
            return String.IsNullOrEmpty(root) ? embedded.Value : LoadCached(Path.Combine(root, RelativePath));
        }
        public static BidModelV2 LoadCached(string path) {
            if (!File.Exists(path)) return embedded.Value;
            var file=new FileInfo(path);
            lock(cacheLock){
                if(cachedModel!=null&&string.Equals(file.FullName,cachedPath,StringComparison.OrdinalIgnoreCase)
                    &&file.LastWriteTimeUtc==cachedModified&&file.Length==cachedLength)return cachedModel;
                long length=file.Length;
                DateTime modified=file.LastWriteTimeUtc;
                var model=Load(file.FullName);
                cachedPath=file.FullName;cachedLength=length;cachedModified=modified;cachedModel=model;
                return model;
            }
        }
        public static BidModelV2 Load(string path) {
            return File.Exists(path) ? Parse(File.ReadAllBytes(path)) : embedded.Value;
        }
        static BidModelV2 Parse(byte[] bytes) {
            string id;
            using(var hash=SHA256.Create())id=BitConverter.ToString(hash.ComputeHash(bytes),0,8).Replace("-","").ToLowerInvariant();
            var json=new JavaScriptSerializer{MaxJsonLength=int.MaxValue};
            var file=json.Deserialize<ModelFile>(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
            if(file==null||file.version!=2||file.examples==null||file.examples.Length==0)
                throw new InvalidDataException("出价模型文件版本错误或无训练样本");
            return new BidModelV2(file,id);
        }
        static double? LogAmount(long? amount){return amount.HasValue?(double?)Math.Log(1+amount.Value/100000.0):null;}
        static double Gap(double? a,double? b,double missing) {
            if(!a.HasValue||!b.HasValue)return a.HasValue||b.HasValue?missing:0;
            return Math.Abs(a.Value-b.Value);
        }
        static double Clamp(double value,double limit){return Math.Max(-limit,Math.Min(limit,value));}
        static double Distance(Features x,Features y,int multiplier) {
            double rank=x.Rank==y.Rank?0:(!x.Rank.HasValue||!y.Rank.HasValue?0.95:0.45*Math.Abs(x.Rank.Value-y.Rank.Value));
            double weight=2.2*Math.Abs(x.Estimate.Value-y.Estimate.Value)+0.6*Gap(x.EstimateChange,y.EstimateChange,0.2)
                +1.5*Gap(x.Rival,y.Rival,0.72)+0.85*Gap(x.RivalChange,y.RivalChange,0.23)+rank;
            if(x.Rank.HasValue)weight+=0.45*Gap(x.Own,y.Own,0.2);
            if(multiplier>0&&!x.Rank.HasValue&&x.Rival.HasValue)weight+=0.35*Gap(x.Own,y.Own,0.2);
            if(x.Tier!=null&&y.Tier!=null&&x.Tier!=y.Tier)weight+=0.15;
            if(x.MarketPeriod!=null&&x.MarketPeriod!=y.MarketPeriod)weight+=2.5;
            return weight;
        }
        static int EarlyMultiplier(int round) {
            switch(round){case 1:return 20;case 2:return 16;case 3:return 13;case 4:return 11;default:return 0;}
        }
        internal static long CloseThreshold(long rival,int multiplier){return rival*multiplier/10+1;}
        static long PreviousLeader(BidModelInput row){return row.previous_rival.HasValue?Math.Max(row.previous_own.GetValueOrDefault(),row.previous_rival.Value):0;}
        static Scenario Project(BidModelInput x,Example y,double distance,int multiplier) {
            double valueFactor=Math.Exp(0.5*Clamp(Math.Log((double)x.estimate.Value/y.estimate.Value),0.8));
            double priceFactor=1;
            if(x.previous_rival.HasValue&&y.previous_rival.HasValue)
                priceFactor=Math.Exp(0.55*Clamp(Math.Log((x.previous_rival.Value+100000.0)/(y.previous_rival.Value+100000.0)),0.9));
            else if(x.previous_rank.HasValue&&y.previous_rank.HasValue&&x.previous_own.GetValueOrDefault()>0&&y.previous_own.GetValueOrDefault()>0)
                priceFactor=Math.Exp(0.35*Clamp(Math.Log((x.previous_own.Value+100000.0)/(y.previous_own.Value+100000.0)),0.75));
            var result=new Scenario{Rival=(long)Math.Round(y.rival.Value*priceFactor),Value=(long)Math.Round(y.value.Value*valueFactor),
                Distance=distance,Weight=Math.Exp(-distance)*y.sample_weight};
            if(multiplier>0){
                long historicLeader=PreviousLeader(y),liveLeader=PreviousLeader(x);
                if(historicLeader>0&&y.rival.Value>=CloseThreshold(historicLeader,multiplier)){
                    result.Counter=true;
                    if(liveLeader>0){
                        long target=CloseThreshold(liveLeader,multiplier);
                        long historicTarget=CloseThreshold(historicLeader,multiplier);
                        result.Rival=Math.Max(result.Rival,Math.Min(MaxBid,target+(long)Math.Round(
                            target*Math.Min(0.25,(y.rival.Value-historicTarget)/(double)historicTarget))));
                    }
                }
                result.Second=Math.Min(result.Rival,(long)Math.Round(y.rival_second.Value*priceFactor));
                if(y.next_close_price.HasValue)result.NextPrice=(long)Math.Round(y.next_close_price.Value*priceFactor);
            }
            return result;
        }
        static long Percentile(Scenario[] values,double target) {
            foreach(var row in values){target-=row.Weight;if(target<=0)return row.Value;}
            return values[values.Length-1].Value;
        }
        public bool NeedsRankFallback(BidModelInput input) {
            return input.number>1&&input.number<=5&&!input.previous_rival.HasValue&&!input.previous_rank.HasValue;
        }
        SortedSet<long> CandidatePrices(BidModelInput input,Scenario[] samples,long cap,string round,long[] steps,HashSet<long> motifs,int multiplier=0) {
            long[] edits;
            bool edited=styleTailEdits.TryGetValue(round,out edits)&&edits!=null;
            var anchors=new HashSet<long>(samples.Where(s=>s.Rival>=0&&s.Rival<cap).Select(s=>s.Rival));
            if(multiplier>0){
                foreach(var sample in samples){
                    anchors.Add(CloseThreshold(sample.Rival,multiplier)-1);
                    anchors.Add(Math.Max(0,(sample.Rival*10+multiplier-1)/multiplier-1));
                }
                if(input.previous_rival.HasValue)anchors.Add(CloseThreshold(input.previous_rival.Value,multiplier)-1);
                anchors.RemoveWhere(anchor=>anchor>=cap);
            }
            if(edited&&input.previous_rival>=0&&input.previous_rival<cap)anchors.Add(input.previous_rival.Value);

            // A whole ten-thousand offer is one key on the game keypad. It is also
            // a candidate at one notch above an observed whole ten-thousand quote.
            var grids=edited?steps.Where(step=>step>10000).Concat(new long[]{10000}).ToArray():steps;
            var candidates=new HashSet<long>(motifs);
            foreach(long anchor in anchors) {
                foreach(long step in grids)candidates.Add((anchor/step+1)*step);
                if(round=="5"){
                    long tick=anchor+1;
                    candidates.Add(edited&&tick%1000==0&&tick%10000!=0?tick+1:tick);
                }
                if(!edited)continue;
                long basis=anchor/10000*10000;
                foreach(long tail in edits) {
                    long price=basis+tail;
                    candidates.Add(price<=anchor?price+10000:price);
                }
            }
            long prior=input.previous_own.GetValueOrDefault();
            if(prior>0&&(motifs.Contains(prior)||grids.Any(step=>prior%step==0)
                ||(edited&&edits.Contains(prior%10000))))
                candidates.Add(prior);
            return new SortedSet<long>(candidates.Where(price=>price>0&&price<=cap
                &&(!edited||price%1000!=0||price%10000==0)));
        }
        long? PatternBid(BidModelInput input,long cap,long middle,string round,long[] steps,HashSet<long> motifs,int multiplier) {
            long forecast=input.patterned_rival_forecast.GetValueOrDefault();
            if(!roundAware||forecast<=0||(input.number!=4&&input.number!=5))return null;
            long target,ceiling=cap;
            if(multiplier>0){
                if(forecast>=middle)return null;
                target=(forecast*10+multiplier-1)/multiplier;
                ceiling=Math.Min(cap,CloseThreshold(forecast,multiplier)-1);
            } else target=forecast+1;
            var synthetic=new BidModelInput{previous_rival=target-1};
            return CandidatePrices(synthetic,new[]{new Scenario{Rival=target-1}},ceiling,round,steps,motifs)
                .Where(price=>price>=target).Select(price=>(long?)price).FirstOrDefault();
        }
        Offer ScorePrice(long price,Scenario[] samples,int multiplier,HashSet<long> motifs,long preferredStep,double precisionCost) {
            var offer=new Offer{Price=price};
            foreach(var sample in samples){
                if(multiplier>0){
                    if(price<CloseThreshold(sample.Rival,multiplier)){
                        if(sample.Rival>=CloseThreshold(Math.Max(price,sample.Second),multiplier))offer.RivalWin+=sample.Weight;
                        else {offer.Continues+=sample.Weight;offer.Later+=sample.Weight*sample.Carry;}
                        continue;
                    }
                } else if(price<=sample.Rival)continue;
                long gain=sample.Value-price;
                offer.Win+=sample.Weight;
                offer.Margin+=sample.Weight*gain;
                offer.WinSquaredWeights+=sample.Weight*sample.Weight;
                if(gain<0)offer.Loss+=sample.Weight;
                offer.Now+=sample.Weight*(gain-penalty*Math.Max(0,-gain));
            }
            offer.Score=offer.Now+offer.Later;
            if(!motifs.Contains(price)&&price%preferredStep!=0)offer.Score-=precisionCost;
            return offer;
        }
        static string BidDirection(long price,long? previous) {
            return previous.GetValueOrDefault()>0?(price<previous?"lower":price>previous?"higher":"same"):null;
        }
        static long HighValueCap(long estimate) {
            return Math.Min(MaxBid,estimate*HighValueCapPercent/100)/HighValueBidUnit*HighValueBidUnit;
        }
        static long HighValueBlockTarget(long estimate,int multiplier){return (estimate*10+multiplier-1)/multiplier;}
        static long RoundUpToBidUnit(long amount){return (amount+HighValueBidUnit-1)/HighValueBidUnit*HighValueBidUnit;}
        internal static bool WasHighValueBlock(int round,long? estimate,long? submitted) {
            if(round<2||round>4||estimate.GetValueOrDefault()<HighValueEstimate||!submitted.HasValue)return false;
            long value=estimate.Value;
            return submitted.Value==Math.Min(HighValueCap(value),RoundUpToBidUnit(HighValueBlockTarget(value,EarlyMultiplier(round))));
        }
        bool LooksLikeBudgetQuote(long amount) {
            long tail=amount%10000;
            if(tail%100==0||tail<10||tail>9990||tail%1000==520||tail==1314||familiarTails.Contains(tail))return false;
            var digits=tail.ToString("D4",System.Globalization.CultureInfo.InvariantCulture);
            int step=digits[1]-digits[0];
            bool consecutive=Math.Abs(step)==1&&digits[2]-digits[1]==step&&digits[3]-digits[2]==step;
            return digits.Distinct().Count()>=3&&!consecutive;
        }
        BidModelDecision DecideHighValue(BidModelInput input,int multiplier) {
            long estimate=input.estimate.Value;
            long cap=HighValueCap(estimate);
            long previousRival=input.previous_rival.GetValueOrDefault();
            long target;
            if(input.number==1){
                target=HighValueOpeningBid;
            } else if(multiplier>0){
                // A rival paying up to the confirmed lot estimate must not be able
                // to close early unless our own spending ceiling binds.
                target=HighValueBlockTarget(estimate,multiplier);
            } else {
                long earlierRival=input.earlier_rival.GetValueOrDefault();
                long previousOwn=input.previous_own.GetValueOrDefault();
                bool wasBehind=input.previous_rank.GetValueOrDefault()>1;
                long rivalFloor=previousRival>0?previousRival:Math.Max(earlierRival,wasBehind?previousOwn:0);
                long projectedRival=Math.Max(rivalFloor,input.patterned_rival_forecast.GetValueOrDefault());
                if(earlierRival>0&&previousRival>earlierRival)
                    projectedRival=Math.Max(projectedRival,previousRival+(previousRival-earlierRival));
                long fallback=previousRival>0?0:(estimate*BlindFinalBidPercent+99)/100;
                target=Math.Max(fallback,projectedRival+1);
            }
            long rounded=RoundUpToBidUnit(target);
            long price=Math.Min(rounded,cap);
            long budget=input.rival_budget_candidate.GetValueOrDefault();
            long previousBudget=input.rival_budget_previous.GetValueOrDefault();
            long premium=RoundUpToBidUnit(budget+1);
            bool budgetLimited=input.number>=3&&budget>0&&input.rival_budget_previous.HasValue&&budget==previousRival&&premium<=price
                &&LooksLikeBudgetQuote(budget)&&(previousBudget==budget||!LooksLikeBudgetQuote(previousBudget));
            if(budgetLimited)price=premium;
            return new BidModelDecision {
                action="bid",stance=budgetLimited?"high_value_budget_edge":multiplier>0?"high_value_block":"high_value_final",
                price=price,model_bid_ceiling=cap,
                reason=budgetLimited?"suspected_rival_budget":rounded>cap?"high_value_budget_limit":"confirmed_high_estimate",
                blocked_rival_ceiling=multiplier>0?(long?)(CloseThreshold(price,multiplier)-1):null,
                direction=BidDirection(price,input.previous_own),
                round_multiplier=multiplier>0?(double?)multiplier/10:null,
                patterned_rival_forecast=multiplier==0?input.patterned_rival_forecast:null
            };
        }
        static long RoundTwoFloor(BidModelInput input,Scenario[] samples,long cap) {
            const int multiplier=16;
            long target=HighValueBlockTarget((input.previous_rival??input.previous_own).GetValueOrDefault(),multiplier);
            var risks=samples.Select(s=>new {
                Price=s.Rival>=CloseThreshold(s.Second,multiplier)?HighValueBlockTarget(s.Rival,multiplier):0,
                s.Weight
            }).OrderBy(s=>s.Price).ThenBy(s=>s.Weight).ToArray();
            double remaining=risks.Sum(s=>s.Weight)*0.80;
            foreach(var risk in risks){
                remaining-=risk.Weight;
                if(remaining<=0){target=Math.Max(target,risk.Price);break;}
            }
            return Math.Min(RoundUpToBidUnit(target),Math.Max(0,cap)/HighValueBidUnit*HighValueBidUnit);
        }
        static void RecordRoundTwoGuard(BidModelDecision decision,BidModelInput input,long price) {
            decision.action="bid";decision.stance="round_two_guard";decision.reason="protect_third_round";
            decision.price=price;decision.round_two_floor=price;decision.blocked_rival_ceiling=CloseThreshold(price,16)-1;
            decision.round_multiplier=1.6;decision.direction=BidDirection(price,input.previous_own);
        }
        public BidModelDecision Decide(BidModelInput input) {
#if NATIVE_CORE
            if (nativeBacked) return NativeCore.Decide(input);
#endif
            return Decide(input,false);
        }
        BidModelDecision Decide(BidModelInput input,bool forceRegular) {
            if(input.number<1||input.number>5)
                return new BidModelDecision{action="insufficient",reason="low_effective_examples"};
            if(input.estimate.GetValueOrDefault()<=0)
                return new BidModelDecision{action="insufficient",reason="no_confirmed_estimate"};
            bool final=input.number==5;
            bool missing=input.number>1&&!input.previous_rival.HasValue;
            bool rankOnly=missing&&input.previous_rank.HasValue;
            if(missing&&!rankOnly)
                return new BidModelDecision{action="insufficient",reason="low_effective_examples",effective_examples=0};
            forceRegular|=rankOnly;
            int multiplier=roundAware&&!forceRegular?EarlyMultiplier(input.number):0;
            bool high=roundAware&&!forceRegular&&input.estimate.Value>=HighValueEstimate;
            if(high&&!final)return DecideHighValue(input,multiplier);
            var features=new Features(input,marketAware);
            var compatible=examples[input.number].Where(e=>(multiplier==0||e.Example.rival_second.HasValue)
                &&(!rankOnly||(e.Example.previous_rank.HasValue&&!e.Example.previous_rival.HasValue))).ToArray();
            if(features.MarketPeriod!=null&&!rankOnly){
                var same=compatible.Where(e=>e.Features.MarketPeriod==features.MarketPeriod).ToArray();
                if(same.Length>=32)compatible=same;
            }
            var samples=compatible.Select(e=>new{e.Example,Distance=Distance(features,e.Features,multiplier)})
                .OrderBy(e=>e.Distance).Take(64).Select(e=>Project(input,e.Example,e.Distance,multiplier)).ToArray();
            double total=samples.Sum(s=>s.Weight);
            double effective=total==0?0:total*total/samples.Sum(s=>s.Weight*s.Weight);
            bool protectThird=roundTwoGuard&&multiplier==16;
            // The rank-only pool contains no visible-price peers, so its ESS is same-mode ESS.
            if(effective<(rankOnly?6:10)||(rankOnly&&samples.Sum(s=>s.Weight*s.Distance)>1.5*total)){
                if(multiplier==0)return new BidModelDecision{action="insufficient",reason="low_effective_examples",effective_examples=Math.Round(effective,1)};
                var fallbackDecision=Decide(input,true);
                if(protectThird){
                    long ceiling=fallbackDecision.value_p25??input.estimate.Value;
                    long floor=RoundTwoFloor(input,new Scenario[0],ceiling);
                    if(floor>fallbackDecision.price.GetValueOrDefault()){
                        RecordRoundTwoGuard(fallbackDecision,input,floor);
                        fallbackDecision.estimated_win=null;fallbackDecision.estimated_loss=null;
                        if(!fallbackDecision.model_bid_ceiling.HasValue)fallbackDecision.model_bid_ceiling=ceiling;
                    }
                }
                return fallbackDecision;
            }
            var values=samples.OrderBy(s=>s.Value).ThenBy(s=>s.Weight).ToArray();
            long lower=Percentile(values,total*0.25),middle=Percentile(values,total*0.5);
            long cap=Math.Min(MaxBid,(long)Math.Round(lower+capFraction*Math.Max(0,middle-lower)));
            bool stressed=rankOnly||input.estimate.Value>=5000000||effective<32;
            if(rankOnly||(final&&stressed))cap=Math.Min(cap,lower*9/10);
            if(final)cap=Math.Min(cap,Math.Min(lower*95/100,input.estimate.Value*18/10));
            if(high)cap=Math.Min(cap,HighValueCap(input.estimate.Value));
            string round=input.number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            long[] steps,motifValues;
            if(!styleSteps.TryGetValue(round,out steps)||steps==null||steps.Length==0)steps=new long[]{1};
            var motifs=new HashSet<long>(styleMotifs.TryGetValue(round,out motifValues)&&motifValues!=null?motifValues:new long[0]);
            var decision=new BidModelDecision{action="withdraw",effective_examples=Math.Round(effective,1),
                value_p25=lower,value_p50=middle,value_mean=(long)Math.Round(values.Sum(s=>s.Value*s.Weight)/total),model_bid_ceiling=cap};
            long? patterned=null;
            if(!forceRegular){
                patterned=PatternBid(input,cap,middle,round,steps,motifs,multiplier);
                if(patterned.HasValue&&!final){
                    decision.action="bid";decision.price=patterned.Value;
                    decision.stance=multiplier>0?"pattern_hold":"pattern_final";
                    decision.direction=BidDirection(patterned.Value,input.previous_own);
                    decision.round_multiplier=multiplier>0?(double?)multiplier/10:null;
                    decision.patterned_rival_forecast=input.patterned_rival_forecast;
                    return decision;
                }
            }
            var candidates=CandidatePrices(input,samples,cap,round,steps,motifs,multiplier);
            var highOffer=high?DecideHighValue(input,0):null;
            if(patterned.HasValue)candidates.Add(patterned.Value);
            if(highOffer!=null&&highOffer.price<=cap)candidates.Add(highOffer.price.Value);
            var reference=multiplier>0?Decide(input,true):null;
            if(reference!=null&&reference.price.HasValue)candidates.Add(reference.price.Value);

            // Discounted expected value of reaching the following round. Some
            // historic auctions ended here, so those samples get a shrunk estimate.
            var known=samples.Where(s=>s.NextPrice.HasValue).ToArray();
            foreach(var sample in known)sample.Carry=0.55*Math.Max(0,sample.Value-sample.NextPrice.Value);
            double knownWeight=known.Sum(s=>s.Weight);
            double fallback=knownWeight>0?known.Sum(s=>s.Weight*s.Carry)/knownWeight*0.7:0;
            foreach(var sample in samples)if(!sample.NextPrice.HasValue)sample.Carry=fallback;

            long preferredStep=Math.Min(10000,steps.Max());
            double precisionCost=preferredStep>1?total*Math.Min(1800,middle*0.0015):0;
            Offer best=null,referenceOffer=null;
            foreach(long price in candidates){
                var offer=ScorePrice(price,samples,multiplier,motifs,preferredStep,precisionCost);
                if(final||rankOnly){
                    double limit=rankOnly?0.125:stressed?0.15:0.25;
                    if(offer.Win<=0||offer.Win*offer.Win<3*offer.WinSquaredWeights||offer.Loss>limit*offer.Win
                        ||offer.Margin<(stressed?0.15:0.08)*price*offer.Win)continue;
                }
                if(reference!=null&&price==reference.price)referenceOffer=offer;
                if(multiplier>0&&(price>lower||offer.Win/total<0.35||offer.Loss>0.125*offer.Win||offer.Now<=offer.Later))continue;
                if(offer.Score>(best==null?0:best.Score))best=offer;
            }
            if(multiplier>0){
                double benchmark=referenceOffer==null?0:Math.Max(0,referenceOffer.Score);
                double referenceWin=referenceOffer==null?0:referenceOffer.Win/total;
                if(best==null||best.Win/total-referenceWin<0.12||best.Score<=benchmark+total*middle*0.025){
                    best=referenceOffer;
                    if(best!=null)decision.model_bid_ceiling=reference.model_bid_ceiling;
                }
                decision.round_multiplier=multiplier/10.0;
                if(input.previous_rival.GetValueOrDefault()>0)decision.previous_close_target=CloseThreshold(input.previous_rival.Value,multiplier);
                if(PreviousLeader(input)>0)decision.estimated_counter_attempt=Math.Round(samples.Where(s=>s.Counter).Sum(s=>s.Weight)/total,4);
            }
            long guardPrice=protectThird?RoundTwoFloor(input,samples,lower):0;
            bool guarded=guardPrice>0&&(best==null||best.Price<guardPrice);
            if(guarded)best=ScorePrice(guardPrice,samples,multiplier,motifs,preferredStep,precisionCost);
            if(best!=null){
                decision.action="bid";decision.price=best.Price;
                var win=best.Win/total;
                decision.estimated_win=Math.Round(win,4);decision.estimated_loss=Math.Round(best.Loss/total,4);
                decision.stance=win>=0.65?"contest":"buy_cheap";
                if(multiplier>0){
                    decision.stance=best.Now>best.Later&&win>=0.25?"early_close":"continue";
                    decision.estimated_rival_close=Math.Round(best.RivalWin/total,4);
                    decision.estimated_continue=Math.Round(best.Continues/total,4);
                }
                decision.direction=BidDirection(best.Price,input.previous_own);
                if(protectThird){
                    decision.round_two_floor=guardPrice;
                    decision.blocked_rival_ceiling=CloseThreshold(best.Price,16)-1;
                }
                if(final&&best.Price==patterned){
                    decision.stance="pattern_final";decision.patterned_rival_forecast=input.patterned_rival_forecast;
                }
                if(highOffer!=null&&best.Price==highOffer.price){
                    decision.stance=highOffer.stance;decision.reason=highOffer.reason;
                    decision.patterned_rival_forecast=input.patterned_rival_forecast;
                }
                if(guarded)RecordRoundTwoGuard(decision,input,guardPrice);
            }
            return decision;
        }
#endif
    }

    // Each entry contains only observations from its live round. A new session clears all prior seats and amounts.
    internal sealed class BidModelHistory {
        sealed class RoundState {
            public int? Rank,Seat;
            public long? Estimate,Own;
            public bool InstrumentUsed;
            public long?[] Reveals=new long?[4];
            public readonly bool[] Conflicts=new bool[4];
        }
        int session;
        string marketPeriod;
        internal static string MarketPeriod(DateTimeOffset time){
            int hour=time.ToOffset(TimeSpan.FromHours(8)).Hour;
            return hour<11||hour>=23?"night":"day";
        }
        readonly Dictionary<int,RoundState> rounds=new Dictionary<int,RoundState>();
        RoundState Get(int s,int r) {
            if(session!=s){rounds.Clear();session=s;marketPeriod=MarketPeriod(DateTimeOffset.UtcNow);}
            RoundState state;
            if(!rounds.TryGetValue(r,out state)){state=new RoundState();rounds.Add(r,state);}
            return state;
        }
        public void Open(int s,int r,int? seat,int[][] ranks) {
            var state=Get(s,r);
            if(seat.HasValue)state.Seat=seat;
            if(seat>=1&&seat<=4&&r>=2&&ranks!=null&&r-2<ranks.Length&&ranks[r-2]!=null)
                state.Rank=ranks[r-2][seat.Value-1];
        }
        public void Estimate(int s,int r,long? estimate){Get(s,r).Estimate=estimate;}
        public void Submitted(int s,int r,long? amount){Get(s,r).Own=amount;}
        public void UsedInstrument(int s,int r){Get(s,r).InstrumentUsed=true;}
        public void Reveal(int s,int r,long?[] values) {
            var state=Get(s,r);
            for(int i=0;i<4;i++) {
                if(!values[i].HasValue)continue;
                if(state.Reveals[i].HasValue&&state.Reveals[i]!=values[i])state.Conflicts[i]=true;
                state.Reveals[i]=values[i];
            }
        }
        static long[] OpponentBids(RoundState state,int? currentSeat) {
            if(state==null||!state.Own.HasValue||state.Conflicts.Any(x=>x))return null;
            if(state.Seat.HasValue&&currentSeat.HasValue&&state.Seat!=currentSeat)return null;
            int? seat=state.Seat??currentSeat;
            if(seat<1||seat>4||!seat.HasValue)return null;
            int self=seat.Value-1;
            if(state.Reveals[self].HasValue&&state.Reveals[self]!=state.Own)return null;
            var bids=new long[3];
            for(int i=0,j=0;i<4;i++) {
                if(i==self)continue;
                if(!state.Reveals[i].HasValue)return null;
                bids[j++]=state.Reveals[i].Value;
            }
            return bids;
        }
        static readonly int[] ScriptRates={2,3,4,5,6,7,8,10,11,12,15,18,20,24,25};
        internal static long? ForecastFormula(IList<long> prices) {
            if(prices.Count<3||prices.Min()<100000)return null;
            long last=prices[prices.Count-1];
            var changes=prices.Skip(1).Select((price,i)=>price-prices[i]).ToArray();
            if(changes.Min()<=0)return null;
            if(changes.Distinct().Count()==1&&changes[0]%1000!=0)return last+changes[0];
            var ratios=changes.Select((delta,i)=>(double)delta/prices[i]).ToArray();
            if(ratios.Min()>=0.02&&ratios.Max()<=0.25&&ratios.Max()-ratios.Min()<=0.00003)
                return (long)Math.Round(last*(1+ratios.Average()));
            long tail=last%10000;
            if(tail==0||prices.Any(price=>price%10000!=tail))return null;
            var rates=ScriptRates.Where(rate=>prices.Skip(1).Select((price,i)=>
                prices[i]*(100+rate)/1000000==price/10000).All(matches=>matches)).ToArray();
            return rates.Length==1?(long?)(last*(100+rates[0])/1000000*10000+tail):null;
        }
        long? ForecastPatternedRivals(int round,int? seat) {
            if((round!=4&&round!=5)||seat<1||seat>4||!seat.HasValue)return null;
            int self=seat.Value-1;
            var prices=Enumerable.Range(0,4).Select(x=>new List<long>()).ToArray();
            for(int n=1;n<round;n++){
                RoundState state;
                if(!rounds.TryGetValue(n,out state)||!state.Own.HasValue||state.Conflicts.Any(x=>x)
                    ||(state.Seat.HasValue&&state.Seat!=seat)
                    ||(state.Reveals[self].HasValue&&state.Reveals[self]!=state.Own))return null;
                for(int index=0;index<4;index++){
                    if(index==self)continue;
                    if(!state.Reveals[index].HasValue)return null;
                    prices[index].Add(state.Reveals[index].Value);
                }
            }
            var forecasts=prices.Where((sequence,index)=>index!=self).Select(ForecastFormula).ToArray();
            return forecasts.Any(x=>!x.HasValue)?null:forecasts.Max();
        }
        public BidModelInput Input(int s,int r,long estimate,LotSize tier) {
            var current=Get(s,r);
            RoundState previous,earlier;
            rounds.TryGetValue(r-1,out previous);rounds.TryGetValue(r-2,out earlier);
            var latest=OpponentBids(previous,current.Seat);
            var prior=OpponentBids(earlier,current.Seat);
            var input=new BidModelInput{number=r,estimate=estimate,tier=LotSizeVision.Name(tier),previous_rank=current.Rank,
                market_period=marketPeriod,instrument_used=current.InstrumentUsed,
                previous_rival=latest==null?null:(long?)latest.Max(),earlier_rival=prior==null?null:(long?)prior.Max(),
                patterned_rival_forecast=ForecastPatternedRivals(r,current.Seat),
                previous_own=previous==null?null:previous.Own,previous_estimate=previous==null||!previous.Own.HasValue?null:previous.Estimate};
            if(r<3||latest==null||prior==null||(!current.Seat.HasValue&&previous.Seat!=earlier.Seat))return input;
            long leader=latest.Max();
            if(leader<=0||prior.Max()>leader||latest.Count(price=>price==leader)!=1)return input;
            if(!rounds.Any(entry=>entry.Key<r&&BidModelV2.WasHighValueBlock(entry.Key,entry.Value.Estimate,entry.Value.Own)))return input;
            for(int i=0;i<latest.Length;i++){
                if(latest[i]==leader)continue;
                if(latest[i]+Math.Max(0,latest[i]-prior[i])>=leader)return input;
            }
            input.rival_budget_candidate=leader;
            input.rival_budget_previous=prior[Array.IndexOf(latest,leader)];
            return input;
        }
    }
}
