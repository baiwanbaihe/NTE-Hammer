using System;
using System.Diagnostics;
using System.IO;
using System.Text;
namespace Hammer {
    public static class WindowDiagnostics {
        public static int Run(string root) {
            var text=new StringBuilder();text.AppendLine(DateTime.Now.ToString("O"));
            text.AppendLine("工具权限="+Win32.IntegrityName(Win32.Integrity((uint)Process.GetCurrentProcess().Id)));
            var settings=Settings.Load(Path.Combine(root,"config.json"));text.AppendLine("绑定标题="+settings.WindowTitle);
            Win32.EnumWindows((h,p)=>{uint pid;Win32.GetWindowThreadProcessId(h,out pid);string name="";try{name=Process.GetProcessById((int)pid).ProcessName;}catch{}
                if(Win32.IsWindowVisible(h)||name.StartsWith("NTE",StringComparison.OrdinalIgnoreCase)) {
                    var cls=new StringBuilder(256);Win32.GetClassName(h,cls,cls.Capacity);Win32.RectangleNative r;Win32.GetClientRect(h,out r);
                    text.AppendLine("HWND="+h+" PID="+pid+" process="+name+" title="+Win32.Title(h)+" class="+cls+" visible="+Win32.IsWindowVisible(h)+" minimized="+Win32.IsIconic(h)+" foreground="+(Win32.GetForegroundWindow()==h)+" client="+(r.Right-r.Left)+"x"+(r.Bottom-r.Top)+" integrity="+Win32.IntegrityName(Win32.Integrity(pid)));
                }return true;
            },IntPtr.Zero);
            File.WriteAllText(Path.Combine(root,"logs/窗口排查.txt"),text.ToString(),Encoding.UTF8);return 0;
        }
    }
}
