using System;
using System.Collections.Generic;
using System.Linq;

namespace Hammer {
    internal static class FinanceExport {
        internal static long? Difference(IEnumerable<PhaseOneEvent> events,string from,string to,bool decrease){
            var aa=events.Where(x=>x.event_kind==from).ToArray();
            var bb=events.Where(x=>x.event_kind==to).ToArray();
            if(aa.Length!=1||bb.Length!=1||aa[0].event_id>=bb[0].event_id||!aa[0].asset_balance.HasValue||!bb[0].asset_balance.HasValue)return null;
            long delta=bb[0].asset_balance.Value-aa[0].asset_balance.Value;
            return decrease?-delta:delta;
        }
        internal static object[] MakeRow(string key,IEnumerable<PhaseOneEvent> events,PhaseOneEvent settlement,long? final){
            long? paid=null;
            if(settlement!=null){
                if(settlement.reason=="未拍得")paid=0;
                if(settlement.reason!=null&&settlement.reason.StartsWith("拍得"))paid=final;
            }
            long? entryDelta=Difference(events,"finance_entry_before","finance_entry_after",true);
            var quoteEvents=events.Where(e=>e.event_kind=="finance_fee_prompt").ToArray();
            long? quote=quoteEvents.Length==1?quoteEvents[0].entry_fee_quote:null;
            long? paidEntry=quote.HasValue&&entryDelta.HasValue&&quote==entryDelta?quote:null;
            string entryStatus=paidEntry.HasValue?"扣款与提示一致":(entryDelta.HasValue?"仅资产差；未确认费用":(quote.HasValue?"仅费用提示；未核实扣款":"无可核实入场费"));
            long? refill=Difference(events,"finance_stock_check_before","finance_stock_refill_after",true);
            if(refill.HasValue&&refill.Value<0)refill=null;
            var toolEvents=events.Where(e=>e.event_kind=="finance_tool_use_after").ToArray();
            var toolDeltas=toolEvents.Select(e=>Difference(events.Where(x=>x.tool_round==e.tool_round),"finance_tool_use_before","finance_tool_use_after",true)).ToArray();
            long? toolDebit=toolDeltas.Length>0&&toolDeltas.All(n=>n.HasValue&&n>=0)?toolDeltas.Sum():null;
            var invBefore=events.Where(e=>e.event_kind=="finance_warehouse_before").ToArray();
            var invAfter=events.Where(e=>e.event_kind=="finance_warehouse_after").ToArray();
            long? stock=invAfter.LastOrDefault()==null?null:invAfter.Last().stock_value;
            long? stockStart=invBefore.Length==1?invBefore[0].stock_value:null;
            long? warehouseDelta=Difference(events,"finance_warehouse_before","finance_warehouse_after",false);
            // This is a whole-warehouse transaction: it can include stock from other rounds.
            long? warehouseSales=warehouseDelta.HasValue&&warehouseDelta>0&&stock.HasValue&&stockStart.HasValue&&stock<stockStart?warehouseDelta:null;
            long? settlementDelta=Difference(events,"finance_settlement_sale_before","finance_settlement_sale_after",false);
            var settlementQuotes=events.Where(e=>e.event_kind=="finance_settlement_sale_quote").ToArray();
            long? offered=settlementQuotes.Length==1?settlementQuotes[0].sale_quote:null;
            long? settlementSales=offered.HasValue&&offered>0&&offered==settlementDelta?offered:null;
            string toolSlots=string.Join("|",toolEvents.Select(e=>e.tool_round+":"+((e.reason??"").Split(':').Last())).ToArray());
            return new object[]{key,settlement==null?null:settlement.reason,paid,
                settlement==null?"未结算":(paid.HasValue?(paid==0?"未拍得":"结果页成交价"):"未识别"),
                quote,entryDelta,paidEntry,entryStatus,refill,toolEvents.Length>0?(object)toolEvents.Length:null,toolSlots,toolDebit,
                warehouseSales,warehouseDelta,settlementDelta,stockStart,stock,
                warehouseSales.HasValue?"仓库余额增加且库存估值减少":(invAfter.Length>0?"仓库已记录；到账未确认":"无仓库结束画面"),offered,settlementSales,settlement==null?null:settlement.fruit_reward};
        }
    }
}
