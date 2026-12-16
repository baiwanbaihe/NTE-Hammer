using System;
using System.IO;
using System.Text;
namespace Hammer {
    public static class RunLog {
        static readonly object Gate = new object();
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static string directory, runFile;
        static DateTime day;

        // Each destination is independent. Never log a logging failure recursively.
        static void BestEffort(Action action) {
            try { action(); } catch (Exception) { }
        }

        public static void Initialize(string root) {
            lock (Gate) {
                directory = Path.Combine(root, "logs");
                runFile = null;
                day = DateTime.MinValue;
                BestEffort(() => Directory.CreateDirectory(directory));
            }
        }

        public static void BeginRun(Settings config = null) {
            lock (Gate) {
                if (directory == null) return;
                runFile = Path.Combine(directory, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".log");
                day = DateTime.Today;
                Write(DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss"));
                if (config != null)
                    BestEffort(() => File.WriteAllText(runFile + ".config.json", Settings.Json.Serialize(config), Utf8));
            }
        }

        public static void Write(string text) {
            lock (Gate) {
                if (directory == null) return;
                if (day != DateTime.Today) {
                    day = DateTime.Today;
                    Write(DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss"));
                }
                BestEffort(() => File.AppendAllText(Path.Combine(directory, "日志.txt"), text + Environment.NewLine, Utf8));
                if (runFile != null)
                    BestEffort(() => File.AppendAllText(runFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + text + Environment.NewLine, Utf8));
            }
        }
    }
}
