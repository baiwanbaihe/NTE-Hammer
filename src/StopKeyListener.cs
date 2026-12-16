using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
namespace Hammer {
    // 钩子只投递消息；保存配置、启动与取消任务均不在低层回调中执行。
    public sealed class GlobalKeyListener:IDisposable {
        public const int StartMessage=0x8010,StopMessage=0x8012;
        delegate IntPtr HookProc(int code,IntPtr message,IntPtr data);
        [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int type,HookProc proc,IntPtr module,uint thread);
        [DllImport("user32.dll",SetLastError=true)] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string module);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window,int message,IntPtr w,IntPtr l);
        readonly IntPtr window;readonly HookProc callback;readonly object gate=new object();
        readonly KeyEdges edges=new KeyEdges();readonly bool[] hookDown=new bool[2];readonly long[] hookAt=new long[2];IntPtr hook;System.Threading.Timer polling;bool disposed;
        public string Mode {get;private set;}
        public GlobalKeyListener(IntPtr target,bool installHook=true) {
            window=target;callback=Handle;
            if(installHook)hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
            Mode=hook!=IntPtr.Zero?"全局 F10 / F12 键盘回调 + 25ms 状态兜底":"全局 F10 / F12 状态检测（回调错误 "+Marshal.GetLastWin32Error()+"）";
            // 即使钩子被系统静默移除，状态检测仍持续工作。
            polling=new System.Threading.Timer(Poll,null,25,25);
        }
        public static bool IsDown(int code,int message,int key){return code>=0&&(key==0x79||key==0x7B)&&(message==0x100||message==0x104);}
        static bool IsPressed(int key){return (GetAsyncKeyState(key)&0x8000)!=0;}
        static bool HasModifier(){
            return IsPressed(0x11)||IsPressed(0x10)||IsPressed(0x12)||IsPressed(0x5B)||IsPressed(0x5C);
        }
        bool Deliver(int key,bool down,bool modified) {
            lock(gate){
                if(disposed)return false;
                int index=key==0x79?0:1;
                hookDown[index]=down;hookAt[index]=System.Diagnostics.Stopwatch.GetTimestamp();
                bool consume;
                if(edges.Feed(key,down,modified,out consume))PostMessage(window,key==0x79?StartMessage:StopMessage,IntPtr.Zero,IntPtr.Zero);
                return consume;
            }
        }
        void Poll(object unused) {
            lock(gate){if(disposed)return;foreach(int key in new[]{0x79,0x7B}) {
                bool down=IsPressed(key);
                // GetAsyncKeyState 在低层回调返回前尚未更新，不能立即清掉钩子的按下边沿。
                int index=key==0x79?0:1;double hookAge=(System.Diagnostics.Stopwatch.GetTimestamp()-hookAt[index])*1000.0/System.Diagnostics.Stopwatch.Frequency;
                // 被钩子吞掉的键可能不会更新异步状态；优先以钩子的真实抬起事件复位。
                // 超时后仍可解除已失效钩子留下的状态，保留轮询接管能力。
                if(down||(!hookDown[index]||hookAge>1200)&&edges.CanPollRelease(key)){
                    bool consume;
                    if(edges.Feed(key,down,key==0x79&&down&&HasModifier(),out consume))
                        PostMessage(window,key==0x79?StartMessage:StopMessage,IntPtr.Zero,IntPtr.Zero);
                }
            }}
        }
        IntPtr Handle(int code,IntPtr message,IntPtr data) {
            if(code>=0) {
                int key=Marshal.ReadInt32(data),msg=message.ToInt32();
                if(key==0x79||key==0x7B) {
                    bool down=IsDown(code,msg,key);
                    if(down||msg==0x101||msg==0x105){
                        const int altDown=0x20;
                        bool modified=key==0x79&&down&&((Marshal.ReadInt32(data,8)&altDown)!=0||HasModifier());
                        if(Deliver(key,down,modified))return new IntPtr(1);
                    }
                }
            }
            return CallNextHookEx(hook,code,message,data);
        }
        public void Dispose(){lock(gate){disposed=true;}if(polling!=null){polling.Dispose();polling=null;}if(hook!=IntPtr.Zero){UnhookWindowsHookEx(hook);hook=IntPtr.Zero;}}
        public static string Probe() {
            var report=new StringBuilder();
            foreach(uint key in new uint[]{0x79,0x7B}) {
                bool ok=Win32.RegisterHotKey(IntPtr.Zero,0x4A30,0x4000,key);int error=ok?0:Marshal.GetLastWin32Error();
                report.AppendLine(((Keys)key)+": RegisterHotKey="+ok+", Win32Error="+error+(error==0?"":" "+new Win32Exception(error).Message));
                if(ok)Win32.UnregisterHotKey(IntPtr.Zero,0x4A30);
            }
            using(var sink=new Form())using(var listener=new GlobalKeyListener(sink.Handle))report.AppendLine(listener.Mode);
            report.AppendLine("F12 is reserved for the debugger; runtime uses a global hook and continuous polling instead.");
            report.AppendLine("https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerhotkey");
            report.AppendLine("No keys were injected.");return report.ToString();
        }
    }
    public sealed class KeyEdges {
        readonly bool[] down=new bool[2],claimed=new bool[2];readonly long[] at=new long[2];
        static int Index(int key){return key==0x79?0:key==0x7B?1:-1;}
        public bool Feed(int key,bool pressed){bool consume;return Feed(key,pressed,false,out consume);}
        internal bool Feed(int key,bool pressed,bool modified,out bool consume){
            consume=false;
            int i=Index(key);
            if(i<0)return false;
            bool edge=pressed&&!down[i];
            if(edge){
                // Route the entire physical press with the modifier state at the initial down.
                claimed[i]=key==0x7B||!modified;
                at[i]=System.Diagnostics.Stopwatch.GetTimestamp();
            }
            consume=claimed[i];
            down[i]=pressed;
            if(!pressed)claimed[i]=false;
            return edge&&consume;
        }
        public bool CanPollRelease(int key){int i=Index(key);return i>=0&&(System.Diagnostics.Stopwatch.GetTimestamp()-at[i])*1000.0/System.Diagnostics.Stopwatch.Frequency>=80;}
    }
}
