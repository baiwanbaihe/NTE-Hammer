using System;
using System.Net;

namespace Hammer {
    public static class TelemetryConfig {
#if !NATIVE_CORE
        public const string DefaultEndpoint = "https://REPLACE_WITH_YOUR_WORKER.workers.dev/v1/ingest";
        public const string DefaultIngestToken = "REPLACE_WITH_YOUR_INGEST_TOKEN";
#endif

        internal static string Endpoint {
            get {
                string env = Environment.GetEnvironmentVariable("HAMMER_TELEMETRY_ENDPOINT");
                if (env != null) return env;
#if NATIVE_CORE
                return NativeCore.GetSecret(1);
#else
                return DefaultEndpoint;
#endif
            }
        }

        internal static string Token {
            get {
                string env = Environment.GetEnvironmentVariable("HAMMER_TELEMETRY_TOKEN");
                if (env != null) return env;
#if NATIVE_CORE
                return NativeCore.GetSecret(2);
#else
                return DefaultIngestToken;
#endif
            }
        }

        internal static void EnableTls() {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 12288); }
            catch (NotSupportedException) { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
            catch (ArgumentException) { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
        }
    }
}
