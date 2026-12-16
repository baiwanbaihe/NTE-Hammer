using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace Hammer {
    static class UiDiagnostics {
        [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
        static IEnumerable<Control> Children(Control root){foreach(Control c in root.Controls){yield return c;foreach(var child in Children(c))yield return child;}}
        // RichEdit ignores WM_PRINTCLIENT on some Windows versions. Ask the same
        // control to render its formatted text into the preview DC, off screen.
        sealed class RichEditPreview : NativeWindow {
            const int Print=0x317, PrintClient=0x318, FormatRange=0x439;
            [StructLayout(LayoutKind.Sequential)]
            struct Format {
                internal IntPtr dc, target;
                internal int x,y,right,bottom,pageX,pageY,pageRight,pageBottom,start,end;
            }
            [DllImport("user32.dll",EntryPoint="SendMessageW")]
            static extern IntPtr Render(IntPtr window,int message,IntPtr draw,ref Format range);
            [DllImport("user32.dll",EntryPoint="SendMessageW")]
            static extern IntPtr Clear(IntPtr window,int message,IntPtr draw,IntPtr range);
            readonly RichTextBox editor;
            public RichEditPreview(RichTextBox editor) {
                this.editor=editor;
                AssignHandle(editor.Handle);
            }
            protected override void WndProc(ref Message m) {
                base.WndProc(ref m);
                if((m.Msg!=Print && m.Msg!=PrintClient) || m.WParam==IntPtr.Zero || editor.TextLength==0)return;
                using(var g=Graphics.FromHdc(m.WParam)) {
                    int width=(int)(editor.ClientSize.Width*1440f/g.DpiX);
                    int height=(int)(editor.ClientSize.Height*1440f/g.DpiY);
                    var range=new Format{dc=m.WParam,target=m.WParam,right=width,bottom=height,
                        pageRight=width,pageBottom=height,end=-1};
                    try { Render(Handle,FormatRange,new IntPtr(1),ref range); }
                    finally { Clear(Handle,FormatRange,IntPtr.Zero,IntPtr.Zero); }
                }
            }
        }
        internal static void RenderPreview(MainForm form,string path) {
            var hooks=new List<RichEditPreview>();
            form.Shown+=(o,e)=>{
                foreach(var editor in Children(form).OfType<RichTextBox>())
                    hooks.Add(new RichEditPreview(editor));
            };
            try { form.RenderPreview(path); }
            finally { foreach(var hook in hooks)if(hook.Handle!=IntPtr.Zero)hook.ReleaseHandle(); }
        }
        static string[] ClippedControls(Form form) {
            var issues=new List<string>();
            foreach(var control in Children(form)) {
                if(!control.Visible || control.Parent==null || control.Parent is ScrollableControl &&
                    ((ScrollableControl)control.Parent).AutoScroll)continue;
                if(!(control is Label || control is Button || control is TableLayoutPanel ||
                    control is Panel || control is RichTextBox))continue;
                var bounds=control.Bounds;
                var available=control.Parent.ClientRectangle;
                available.Inflate(1,1);
                if(bounds.Width>0 && bounds.Height>0 && available.Contains(bounds))continue;
                var name=control is RichTextBox ? "log" : control.Text;
                issues.Add(control.GetType().Name+" "+name+" "+bounds+" parent="+control.Parent.ClientSize);
            }
            return issues.ToArray();
        }
        public static int Run(string root,string label) {
            if(label.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new ArgumentException("无效检查名称");
            MainForm.RenderOnly=true;string dir=Path.Combine(root,"tests/output/live_"+label);Directory.CreateDirectory(dir);
            var watch=Stopwatch.StartNew();long constructorMs,shownMs=0,shownTicks=0;int stage=0;Exception failure=null;
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            using(var form=new MainForm(root,true))using(var timer=new Timer{Interval=350}) {
                constructorMs=watch.ElapsedMilliseconds;form.ShowInTaskbar=false;form.TopMost=true;form.StartPosition=FormStartPosition.CenterScreen;
                form.Shown+=(o,e)=>{shownMs=watch.ElapsedMilliseconds;shownTicks=DateTime.UtcNow.Ticks;if(label=="auction_log")form.ShowAuctionLogExample();timer.Start();};
                timer.Tick+=(o,e)=>{try {
                    if(stage==0){Capture(form,Path.Combine(dir,"initial.png"));stage++;foreach(var c in Children(form).Where(c=>c.Visible && c.Width>0 && c.Height>0)){c.Invalidate(new Rectangle(0,0,Math.Min(20,c.Width),c.Height));c.Update();}return;}
                    if(stage==1){
                        Capture(form,Path.Combine(dir,"partial_repaint.png"));
                        stage++;
                        for(int step=0;step<6;step++){
                            form.Size=new Size(form.Width+16,form.Height+10);
                            form.Update();
                        }
                        Capture(form,Path.Combine(dir,"resized.png"));
                        return;
                    }
                    var clipped=ClippedControls(form);
                    bool clean;
                    using(var initial=new Bitmap(Path.Combine(dir,"initial.png")))
                    using(var screen=new Bitmap(Path.Combine(dir,"partial_repaint.png")))
                    using(var resized=new Bitmap(Path.Combine(dir,"resized.png"))) {
                        clean=initial.Size==screen.Size && screen.Width>0 && screen.Height>0 && resized.Width>initial.Width && resized.Height>initial.Height && clipped.Length==0;
                    }
                    if(!clean)failure=new Exception("界面控件或重绘尺寸异常，请查看 "+Path.Combine(dir,"timing.json"));
                    File.WriteAllText(Path.Combine(dir,"timing.json"),Settings.Json.Serialize(new {ConstructorMs=constructorMs,ShownMs=shownMs,ShownUtcTicks=shownTicks,ProcessToShownMs=(shownTicks-Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks)/10000.0,LauncherMs=AppDomain.CurrentDomain.GetData("Hammer.LauncherMs"),ConsoleWindow=GetConsoleWindow().ToInt64(),RenderingClean=clean,ClippedControls=clipped}));timer.Stop();form.Close();
                }catch(Exception ex){failure=ex;timer.Stop();form.Close();}};
                Application.Run(form);
            }
            if(failure!=null)throw failure;return 0;
        }
        static void Capture(Form form,string path){form.Update();var rect=form.RectangleToScreen(form.ClientRectangle);using(var bitmap=new Bitmap(rect.Width,rect.Height,PixelFormat.Format32bppArgb)){using(var g=Graphics.FromImage(bitmap))g.CopyFromScreen(rect.Location,Point.Empty,rect.Size,CopyPixelOperation.SourceCopy);bitmap.Save(path,ImageFormat.Png);}}
    }
}
