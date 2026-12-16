using System;
using System.IO;

namespace Hammer {
    public static class AppPaths {
        public const string AppVersion = "2.0.1-dist";

        public static string ResolveRuntimeRoot(string explicitRoot = null) {
            string path = String.IsNullOrWhiteSpace(explicitRoot)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JikeLuochui")
                : Path.GetFullPath(explicitRoot);
            return Directory.CreateDirectory(path).FullName;
        }

        public static string DefaultScreenshotDir(string runtimeRoot = null) {
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (!String.IsNullOrWhiteSpace(pictures))
                return Path.Combine(pictures, "HammerShots");
            string baseDir = String.IsNullOrWhiteSpace(runtimeRoot) ? ResolveRuntimeRoot() : Path.GetFullPath(runtimeRoot);
            return Path.Combine(baseDir, "shots");
        }
    }
}
