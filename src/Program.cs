using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Hammer {
    static class Program {
        [STAThread] static int Main(string[] args) {
            string root = null;
            try {
                TelemetryConfig.EnableTls();
                var options = new List<string>();
                for (int i = 0; i < args.Length; i++) {
                    if (args[i] != "--data-dir") { options.Add(args[i]); continue; }
                    if (++i == args.Length || String.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--"))
                        throw new ArgumentException("--data-dir 缺少目录");
                    root = args[i];
                }
                root = AppPaths.ResolveRuntimeRoot(root);
                Win32.SetProcessDPIAware();
                RunLog.Initialize(root);
                string mode = options.Count == 0 ? "" : options[0];
                string value = options.Count > 1 ? options[1] : null;
                if (mode == "--ui-live-check") return UiDiagnostics.Run(root, value ?? "check");
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
#if !PUBLIC_RELEASE
                if (mode == "--self-test") return SelfTests.Run(root);
#endif
                if (mode == "--render-preview") {
                    string path = Path.GetFullPath(value ?? Path.Combine(root, "tests/output/interface.png"));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    MainForm.RenderOnly = true;
                    using (var form = new MainForm(root, true)) UiDiagnostics.RenderPreview(form, path);
                    return 0;
                }
                if (mode != "" && mode != "--model-control") throw new ArgumentException("未知参数 " + mode);
                bool created;
                using (var mutex = new System.Threading.Mutex(true, @"Local\HammerStandaloneEditable", out created)) {
                    if (!created) { MessageBox.Show("独立工具已经打开。更新后请先关闭旧窗口，再重新启动。","即刻落槌"); return 0; }
                    Application.Run(new MainForm(root, true));
                    return 0;
                }
            } catch (Exception ex) {
                try {
                    if (root != null) {
                        Directory.CreateDirectory(Path.Combine(root,"logs"));
                        File.WriteAllText(Path.Combine(root,"logs/startup-error.txt"),ex.ToString(),Encoding.UTF8);
                    }
                } catch (IOException) {} catch (UnauthorizedAccessException) {}
                if (args.Length == 0) MessageBox.Show(ex.Message,"即刻落槌 · 启动失败");
                return 1;
            }
        }
    }
}
