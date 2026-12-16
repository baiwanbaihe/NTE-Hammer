using System;
using System.Threading;
namespace Hammer {
    public sealed class RetryLimitException:Exception {public RetryLimitException(string message,Exception inner):base(message,inner){}}
    public static class Recovery {
        public const int Limit=3;
        public static void Run(string step,Action action,Action repair,Action<int> delay,Action<string> log) {
            for(int attempt=1;attempt<=Limit;attempt++) {
                try{action();if(attempt>1)log("自动恢复成功："+step);return;}
                catch(OperationCanceledException){throw;}
                // 已连续失败三次的内层步骤直接结束，不能嵌套成九次或二十七次重试。
                catch(RetryLimitException){throw;}
                catch(Exception ex) {
                    log("步骤异常："+step+"（连续 "+attempt+"/"+Limit+"） "+ex.Message);
                    if(attempt==Limit)throw new RetryLimitException(step+"连续失败 "+Limit+" 次，已停止："+ex.Message,ex);
                    log("流程：自动修正 "+step+" · "+attempt+"/"+Limit);
                    delay(500+attempt*250);
                    try{if(repair!=null)repair();}
                    catch(OperationCanceledException){throw;}
                    catch(RetryLimitException){throw;}
                    catch(Exception correction){log("修正过程："+correction.Message+"；重新识别后继续尝试");}
                }
            }
        }
    }
}
