using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace Hammer {
    // 只向本工具自己创建的本地表面注入输入，不绑定、不启动游戏。
    public static class InputDiagnostics {
        sealed class Sink:Form {
            public int Starts,Stops;public Action Stop;
            protected override void WndProc(ref Message m){if(m.Msg==GlobalKeyListener.StartMessage)Starts++;if(m.Msg==GlobalKeyListener.StopMessage){Stops++;if(Stop!=null)Stop();}base.WndProc(ref m);}
        }
        sealed class Surface:Form {
            public int Clicks,Ms,Wheel;readonly Bitmap image;
            public Surface(PatternLibrary library) {
                Text="即刻落槌 · 本地输入验证窗口";FormBorderStyle=FormBorderStyle.None;ClientSize=new Size(1920,1080);StartPosition=FormStartPosition.Manual;Location=Screen.PrimaryScreen.Bounds.Location;ShowInTaskbar=false;KeyPreview=true;
                image=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(image)){g.Clear(Color.FromArgb(30,32,36));g.DrawString("本地输入验证：仅测试全局快捷键、识别和点击，不运行游戏",new Font("Microsoft YaHei UI",22),Brushes.White,40,170);g.FillRectangle(Brushes.SteelBlue,560,460,180,90);g.DrawString("点击检测区域",SystemFonts.DefaultFont,Brushes.White,590,490);}
                var feature=library.Patterns["p42165"];foreach(var rule in PixelFrame.Rules(feature))if(!rule.Negative)image.SetPixel(1250+rule.X,50+rule.Y,Color.FromArgb(rule.R,rule.G,rule.B));
                MouseDown+=(o,e)=>{if(e.Button==MouseButtons.Left&&e.X>=560&&e.X<=740&&e.Y>=460&&e.Y<=550)Clicks++;};
                KeyDown+=(o,e)=>{if(e.KeyCode==Keys.M)Ms++;};MouseWheel+=(o,e)=>Wheel+=e.Delta;
            }
            protected override void OnPaint(PaintEventArgs e){e.Graphics.DrawImageUnscaled(image,0,0);}
            protected override void Dispose(bool disposing){if(disposing)image.Dispose();base.Dispose(disposing);}
        }
        static void Require(bool ok,string name,List<string> checks){if(!ok)throw new Exception(name);checks.Add("PASS "+name);}
        static async Task Key(IntPtr target,int key,bool repeat=false) {
            if(Win32.GetForegroundWindow()!=target)throw new Exception("本地测试窗口失去前台，输入验证中止。");
            await Task.Run(()=>{Win32.KeyInput(key,false);try{Thread.Sleep(100);if(repeat){Win32.KeyInput(key,false);Thread.Sleep(100);Win32.KeyInput(key,false);Thread.Sleep(100);}}finally{Win32.KeyInput(key,true);}});
            await Task.Delay(100);
        }
        public static int Run(string root) {
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var checks=new List<string>();Exception error=null;double cancelMs=0;string mode="";bool background=false;
            var lib=new PatternLibrary(root);string dir=Path.Combine(root,"tests/output/input-smoke");Directory.CreateDirectory(dir);
            using(var sink=new Sink{Text="即刻落槌快捷键测试接收器",ShowInTaskbar=false,Size=new Size(320,140)})
            using(var surface=new Surface(lib))using(var token=new CancellationTokenSource()) {
                sink.Shown+=async(o,e)=>{
                    try {
                        using(var listener=new GlobalKeyListener(sink.Handle)) {
                            mode=listener.Mode;await Task.Delay(150);Win32.ShowWindowAsync(sink.Handle,5);sink.Activate();Win32.SetForegroundWindow(sink.Handle);await Task.Delay(100);surface.Show();Win32.ShowWindowAsync(surface.Handle,5);surface.Activate();Win32.SetForegroundWindow(surface.Handle);await Task.Delay(250);checks.Add("foreground="+Win32.Title(Win32.GetForegroundWindow())+" surfaceVisible="+Win32.IsWindowVisible(surface.Handle));background=Win32.GetForegroundWindow()==surface.Handle&&Win32.GetForegroundWindow()!=sink.Handle;
                            Require(background,"listener window is in background",checks);
                            await Key(surface.Handle,0x79,true);Require(sink.Starts==1,"background F10 delivered once while held and repeated",checks);
                            await Key(surface.Handle,0x79);Require(sink.Starts==2,"second F10 press delivered after release",checks);
                            await Key(surface.Handle,0x7B,true);Require(sink.Stops==1,"background F12 delivered once while held and repeated",checks);
                            sink.Activate();await Task.Delay(100);
                            Require(Win32.GetForegroundWindow()==sink.Handle,"start is initiated with the tool foreground",checks);
                            var config=new Settings{WindowTitle=surface.Text};IntPtr bound=NativeGame.PrepareWindow(config,s=>checks.Add(s));
                            Require(Win32.GetForegroundWindow()==surface.Handle,"start activates the bound target window",checks);
                            using(var io=new NativeGame(config,lib,token.Token,s=>checks.Add(s),dir,bound)) {
                                bool recognized=await Task.Run(()=>{var p=io.Find("p42165");io.Click(650,500,0);io.Key(0x4D);io.Wheel(-1);return p.HasValue&&p.Value==new Point(1250,50);});
                                await Task.Delay(100);
                                Require(recognized,"real screen capture matches original auction color feature",checks);
                                Require(surface.Clicks==1,"SendInput mouse click reaches the bound window",checks);
                                Require(surface.Ms==1,"scan-code keyboard input reaches the bound window",checks);
                                Require(surface.Wheel==-120,"wheel input reaches the bound window",checks);
                                await Task.Run(()=>io.Checkpoint("本地输入检查"));
                                Require(File.Exists(Path.Combine(dir,"logs/diagnostics/本地输入检查.png"))&&File.Exists(Path.Combine(dir,"logs/diagnostics/本地输入检查.txt")),"native diagnostic screenshot and feature report are saved",checks);
                                sink.Activate();await Task.Delay(100);var pausedClick=Task.Run(()=>io.Click(650,500,0));
                                await Task.Delay(200);
                                Require(!pausedClick.IsCompleted&&surface.Clicks==1,"losing foreground pauses input without clicking another window",checks);
                                surface.Activate();await Task.Delay(100);
                                if(await Task.WhenAny(pausedClick,Task.Delay(2000))!=pausedClick){token.Cancel();throw new Exception("foreground resume timed out");}
                                await pausedClick;await Task.Delay(100);
                                Require(surface.Clicks==2,"returning to foreground resumes the pending target click",checks);
                                // 保持长等待期间由后台接收器处理 F12，验证取消能打断任务。
                                sink.Stop=()=>token.Cancel();var waiting=Task.Run(()=>{try{io.Delay(30000);return false;}catch(OperationCanceledException){return true;}});
                                var watch=Stopwatch.StartNew();await Key(surface.Handle,0x7B);bool cancelled=await waiting;cancelMs=watch.Elapsed.TotalMilliseconds;
                                Require(cancelled&&cancelMs<1500,"global F12 interrupts a running wait promptly",checks);
                                Require((Control.MouseButtons&MouseButtons.Left)==0,"mouse is released after automation",checks);
                                using(var bmp=new Bitmap(1920,1080,PixelFormat.Format32bppArgb)){using(var g=Graphics.FromImage(bmp))g.CopyFromScreen(surface.Location,Point.Empty,bmp.Size);bmp.Save(Path.Combine(dir,"surface.png"),ImageFormat.Png);}
                            }
                        }
                        using(var polling=new GlobalKeyListener(sink.Handle,false)) {
                            int starts=sink.Starts,stops=sink.Stops;sink.Stop=null;
                            await Key(surface.Handle,0x79,true);await Key(surface.Handle,0x7B,true);
                            Require(sink.Starts==starts+1&&sink.Stops==stops+1,"polling fallback detects both global keys without a keyboard hook",checks);
                        }
                    }catch(Exception ex){error=ex;}
                    finally{surface.Close();sink.Close();}
                };
                Application.Run(sink);
                File.WriteAllText(Path.Combine(dir,"result.json"),Settings.Json.Serialize(new{Success=error==null,Background=background,Mode=mode,StartCount=sink.Starts,StopCount=sink.Stops,MouseClicks=surface.Clicks,KeyM=surface.Ms,WheelDelta=surface.Wheel,CancelMs=cancelMs,Checks=checks,Error=error==null?null:error.ToString(),Scope="Local test windows only. No game inputs."}));
            }
            return error==null?0:1;
        }
    }
}
