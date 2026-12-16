using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Hammer {
    public static class EmbeddedAssets {
#if NATIVE_CORE
        static readonly Dictionary<string, int> EncryptedAssetMap = new Dictionary<string, int>(StringComparer.Ordinal) {
            { "Hammer.Assets.activity-entry.json", 0 },
            { "Hammer.Assets.bid-input.json", 1 },
            { "Hammer.Assets.digits.json", 2 },
            { "Hammer.Assets.finance-glyphs.json", 3 },
            { "Hammer.Assets.glyphs.json", 4 },
            { "Hammer.Assets.patterns.json", 5 },
            { "Hammer.Assets.tails.json", 6 }
        };
#endif

        public static Stream OpenResource(string resourceName) {
#if NATIVE_CORE
            int assetId;
            if (EncryptedAssetMap.TryGetValue(resourceName, out assetId)) {
                string encName = "Hammer.Assets.a" + assetId + ".enc";
                using (var encStream = typeof(EmbeddedAssets).Assembly.GetManifestResourceStream(encName)) {
                    if (encStream == null) throw new FileNotFoundException("缺少加密资源 " + encName);
                    using (var ms = new MemoryStream()) {
                        encStream.CopyTo(ms);
                        byte[] plain = NativeCore.DecryptAsset(assetId, ms.ToArray());
                        return new MemoryStream(plain, false);
                    }
                }
            }
#endif
            var stream = typeof(EmbeddedAssets).Assembly.GetManifestResourceStream(resourceName);
            if (stream == null) throw new FileNotFoundException("缺少内嵌资源 " + resourceName);
            return stream;
        }

        static Stream Open(string root, string relativePath, string resourceName) {
            if (!String.IsNullOrEmpty(root)) {
                string file = Path.Combine(root, relativePath);
                if (File.Exists(file)) return File.OpenRead(file);
            }
            return OpenResource(resourceName);
        }

        public static byte[] ReadBytes(string root, string relativePath, string resourceName) {
            using (var stream = Open(root, relativePath, resourceName))
            using (var buffer = new MemoryStream()) {
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        public static string ReadText(string root, string relativePath, string resourceName) {
            using (var reader = new StreamReader(Open(root, relativePath, resourceName), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        public static string ReadGzipText(string root, string relativePath, string resourceName) {
            using (var stream = Open(root, relativePath, resourceName))
            using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
            using (var reader = new StreamReader(gzip, Encoding.UTF8))
                return reader.ReadToEnd();
        }
    }
}
