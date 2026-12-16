using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Hammer {
    internal static class NativeCore {
        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        internal struct NativeBidInput {
            public uint mask;
            public int number, previous_rank, tier, market_period, instrument_used;
            public long estimate, previous_rival, earlier_rival, previous_own, previous_estimate;
            public long patterned_rival_forecast, rival_budget_candidate, rival_budget_previous;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        internal struct NativeBidOutput {
            public uint mask;
            public int action, reason, stance, direction;
            public long price, value_p25, value_p50, value_mean, model_bid_ceiling;
            public double effective_examples, estimated_win, estimated_loss, round_multiplier;
            public double estimated_counter_attempt, estimated_rival_close, estimated_continue;
            public long previous_close_target, patterned_rival_forecast, blocked_rival_ceiling, round_two_floor;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnInit();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnMeta(StringBuilder id, int idCap, StringBuilder policy, int policyCap, StringBuilder trained, int trainedCap);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnDecide(ref NativeBidInput input, out NativeBidOutput output);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnSecret(int kind, StringBuilder buf, int cap);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FnDecrypt(int assetId, byte[] cipher, int cipherLen, byte[] plain, int plainCap);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string lpFileName);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        static readonly object Gate = new object();
        static bool loaded;
        static IntPtr module;
        static FnInit fnInit;
        static FnMeta fnMeta;
        static FnDecide fnDecide;
        static FnSecret fnSecret;
        static FnDecrypt fnDecrypt;

        static readonly string[] Actions = { null, "bid", "withdraw", "insufficient" };
        static readonly string[] Reasons = {
            null, "suspected_rival_budget", "high_value_budget_limit", "confirmed_high_estimate",
            "protect_third_round", "no_confirmed_estimate", "low_effective_examples"
        };
        static readonly string[] Stances = {
            null, "high_value_budget_edge", "high_value_block", "high_value_final",
            "round_two_guard", "pattern_hold", "pattern_final", "contest", "buy_cheap",
            "early_close", "continue"
        };
        static readonly string[] Directions = { null, "lower", "higher", "same" };

        static T Bind<T>(string name) where T : class {
            IntPtr proc = GetProcAddress(module, name);
            if (proc == IntPtr.Zero) throw new InvalidOperationException("核心模块符号缺失");
            return Marshal.GetDelegateForFunctionPointer(proc, typeof(T)) as T;
        }

        static byte[] ReadCoreBytes() {
            using (var stream = typeof(NativeCore).Assembly.GetManifestResourceStream("Hammer.Assets.core.bin")) {
                if (stream == null) throw new FileNotFoundException("缺少原生核心模块");
                using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
                using (var ms = new MemoryStream()) {
                    gzip.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        static string HashHex(byte[] data) {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        internal static void EnsureLoaded() {
            if (loaded) return;
            lock (Gate) {
                if (loaded) return;
                byte[] dllBytes = ReadCoreBytes();
                string expectedHash = HashHex(dllBytes);
                string binDir = Path.Combine(AppPaths.ResolveRuntimeRoot(null), "bin");
                Directory.CreateDirectory(binDir);
                string dllPath = Path.Combine(binDir, "hc_" + expectedHash.Substring(0, 12) + ".dll");

                bool match = false;
                if (File.Exists(dllPath)) {
                    try { match = string.Equals(HashHex(File.ReadAllBytes(dllPath)), expectedHash, StringComparison.Ordinal); }
                    catch { match = false; }
                }
                if (!match) {
                    string tempPath = dllPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try {
                        File.WriteAllBytes(tempPath, dllBytes);
                        if (File.Exists(dllPath)) {
                            try { File.Delete(dllPath); } catch { }
                        }
                        if (!File.Exists(dllPath)) File.Move(tempPath, dllPath);
                        else {
                            // Another process already placed it; load from private verified path if hash differs.
                            if (!string.Equals(HashHex(File.ReadAllBytes(dllPath)), expectedHash, StringComparison.Ordinal)) {
                                dllPath = tempPath;
                                tempPath = null;
                            }
                        }
                    } finally {
                        if (tempPath != null && File.Exists(tempPath)) {
                            try { File.Delete(tempPath); } catch { }
                        }
                    }
                }

                module = LoadLibraryW(dllPath);
                if (module == IntPtr.Zero) throw new InvalidOperationException("无法加载原生核心模块 (" + Marshal.GetLastWin32Error() + ")");

                fnInit = Bind<FnInit>("hc_init");
                fnMeta = Bind<FnMeta>("hc_meta");
                fnDecide = Bind<FnDecide>("hc_decide");
                fnSecret = Bind<FnSecret>("hc_secret");
                fnDecrypt = Bind<FnDecrypt>("hc_decrypt_blob");

                if (fnInit() != 1) throw new InvalidDataException("原生核心模块初始化失败");
                loaded = true;
            }
        }

        internal static void GetMeta(out string id, out string policy, out string trainedBefore) {
            EnsureLoaded();
            var idBuf = new StringBuilder(64);
            var polBuf = new StringBuilder(64);
            var trBuf = new StringBuilder(64);
            if (fnMeta(idBuf, 64, polBuf, 64, trBuf, 64) != 1)
                throw new InvalidDataException("无法读取核心元数据");
            id = idBuf.ToString();
            policy = polBuf.ToString();
            trainedBefore = trBuf.ToString();
        }

        internal static string GetSecret(int kind) {
            EnsureLoaded();
            var buf = new StringBuilder(512);
            int n = fnSecret(kind, buf, 512);
            if (n < 0) return "";
            if (n >= 512) {
                buf = new StringBuilder(n + 8);
                n = fnSecret(kind, buf, buf.Capacity);
                if (n < 0) return "";
            }
            return buf.ToString();
        }

        internal static byte[] DecryptAsset(int assetId, byte[] cipher) {
            EnsureLoaded();
            var plain = new byte[cipher.Length];
            int n = fnDecrypt(assetId, cipher, cipher.Length, plain, plain.Length);
            if (n != cipher.Length) throw new InvalidDataException("内嵌数据解密校验失败");
            return plain;
        }

        internal static BidModelDecision Decide(BidModelInput x) {
            EnsureLoaded();
            var n = new NativeBidInput {
                number = x.number,
                tier = x.tier == "少" ? 1 : x.tier == "中等" ? 2 : x.tier == "多" ? 3 : 0,
                market_period = x.market_period == "night" ? 1 : x.market_period == "day" ? 2 : 0,
                instrument_used = x.instrument_used.HasValue ? (x.instrument_used.Value ? 1 : 0) : -1
            };
            if (x.estimate.HasValue) { n.mask |= 1u << 0; n.estimate = x.estimate.Value; }
            if (x.previous_rival.HasValue) { n.mask |= 1u << 1; n.previous_rival = x.previous_rival.Value; }
            if (x.earlier_rival.HasValue) { n.mask |= 1u << 2; n.earlier_rival = x.earlier_rival.Value; }
            if (x.previous_own.HasValue) { n.mask |= 1u << 3; n.previous_own = x.previous_own.Value; }
            if (x.previous_estimate.HasValue) { n.mask |= 1u << 4; n.previous_estimate = x.previous_estimate.Value; }
            if (x.previous_rank.HasValue) { n.mask |= 1u << 5; n.previous_rank = x.previous_rank.Value; }
            if (x.patterned_rival_forecast.HasValue) { n.mask |= 1u << 6; n.patterned_rival_forecast = x.patterned_rival_forecast.Value; }
            if (x.rival_budget_candidate.HasValue) { n.mask |= 1u << 7; n.rival_budget_candidate = x.rival_budget_candidate.Value; }
            if (x.rival_budget_previous.HasValue) { n.mask |= 1u << 8; n.rival_budget_previous = x.rival_budget_previous.Value; }

            NativeBidOutput o;
            if (fnDecide(ref n, out o) != 1) throw new InvalidOperationException("核心决策计算失败");

            return new BidModelDecision {
                action = (o.action >= 0 && o.action < Actions.Length) ? Actions[o.action] : null,
                reason = (o.reason >= 0 && o.reason < Reasons.Length) ? Reasons[o.reason] : null,
                stance = (o.stance >= 0 && o.stance < Stances.Length) ? Stances[o.stance] : null,
                direction = (o.direction >= 0 && o.direction < Directions.Length) ? Directions[o.direction] : null,
                price = (o.mask & (1u << 0)) != 0 ? (long?)o.price : null,
                value_p25 = (o.mask & (1u << 1)) != 0 ? (long?)o.value_p25 : null,
                value_p50 = (o.mask & (1u << 2)) != 0 ? (long?)o.value_p50 : null,
                value_mean = (o.mask & (1u << 3)) != 0 ? (long?)o.value_mean : null,
                model_bid_ceiling = (o.mask & (1u << 4)) != 0 ? (long?)o.model_bid_ceiling : null,
                effective_examples = (o.mask & (1u << 5)) != 0 ? (double?)o.effective_examples : null,
                estimated_win = (o.mask & (1u << 6)) != 0 ? (double?)o.estimated_win : null,
                estimated_loss = (o.mask & (1u << 7)) != 0 ? (double?)o.estimated_loss : null,
                round_multiplier = (o.mask & (1u << 8)) != 0 ? (double?)o.round_multiplier : null,
                estimated_counter_attempt = (o.mask & (1u << 9)) != 0 ? (double?)o.estimated_counter_attempt : null,
                estimated_rival_close = (o.mask & (1u << 10)) != 0 ? (double?)o.estimated_rival_close : null,
                estimated_continue = (o.mask & (1u << 11)) != 0 ? (double?)o.estimated_continue : null,
                previous_close_target = (o.mask & (1u << 12)) != 0 ? (long?)o.previous_close_target : null,
                patterned_rival_forecast = (o.mask & (1u << 13)) != 0 ? (long?)o.patterned_rival_forecast : null,
                blocked_rival_ceiling = (o.mask & (1u << 14)) != 0 ? (long?)o.blocked_rival_ceiling : null,
                round_two_floor = (o.mask & (1u << 15)) != 0 ? (long?)o.round_two_floor : null
            };
        }
    }
}
