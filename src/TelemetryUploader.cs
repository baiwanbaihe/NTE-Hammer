using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Hammer {
    public sealed class TelemetryUploader : IDisposable {
        const int MaxPending = 1000, MaxRejected = 200, TimeoutMs = 10000;
        const int BundleThreshold = 5, MaxBundleBatches = 50, MaxBundlePlainBytes = 460 * 1024;
        readonly object gate = new object();
        readonly Queue<Batch> writes = new Queue<Batch>();
        readonly string pending, rejected, token;
        readonly Uri endpoint;
        readonly Thread sender;
        readonly Action<string> debug;
        bool writing, stopping, wake, aborted;
        readonly HashSet<CompetitionCapture> captures = new HashSet<CompetitionCapture>();
        HttpWebRequest active;

        sealed class Batch {
            public string run, auction, model;
            public object[] events;
        }

        public bool IsConfigured { get; private set; }
        public string InstallId { get; private set; }

        public TelemetryUploader(string runtimeRoot, Action<string> debugLog = null) {
            debug = debugLog;
            string folder = Path.Combine(runtimeRoot, "telemetry");
            pending = Path.Combine(folder, "pending");
            rejected = Path.Combine(folder, "rejected");
            InstallId = Guid.NewGuid().ToString("N");
            try {
                Directory.CreateDirectory(pending);
                string path = Path.Combine(folder, "install_id");
                Guid id;
                if (File.Exists(path) && Guid.TryParseExact(File.ReadAllText(path), "N", out id))
                    InstallId = id.ToString("N");
                else File.WriteAllText(path, InstallId, new UTF8Encoding(false));
                TrimQueue();
            } catch (Exception ex) { Report(ex); }

            token = TelemetryConfig.Token;
            string url = TelemetryConfig.Endpoint;
            IsConfigured = !String.IsNullOrWhiteSpace(url)
                && url.IndexOf("REPLACE_WITH_YOUR_WORKER", StringComparison.OrdinalIgnoreCase) < 0
                && !String.IsNullOrWhiteSpace(token) && !token.Contains("REPLACE_WITH_YOUR_INGEST_TOKEN")
                && token.All(c => c >= 33 && c <= 126)
                && Uri.TryCreate(url, UriKind.Absolute, out endpoint) && endpoint.UserInfo.Length == 0
                && (endpoint.Scheme == "https" || (endpoint.Scheme == "http" && endpoint.IsLoopback));
            if (IsConfigured) {
                TelemetryConfig.EnableTls();
                sender = new Thread(UploadLoop) { IsBackground = true, Name = "Hammer telemetry" };
                wake = true;
                sender.Start();
            }
        }

        void Report(Exception ex) {
            // Never forward URLs, headers, server response bodies or local paths to the UI.
            if (debug != null) try { debug(ex.GetType().Name); } catch (Exception) {}
        }

        // A cancelled NativeGame may still be producing its final run_end.
        internal void BeginCapture(CompetitionCapture capture) {
            lock (gate) if (!stopping) captures.Add(capture);
        }
        internal void EndCapture(CompetitionCapture capture) {
            lock (gate) { captures.Remove(capture); Monitor.PulseAll(gate); }
        }

        public void EnqueueAuction(string runId, string auctionId, string modelId, IList<object> events) {
            if (events == null || events.Count == 0) return;
            var batch = new Batch { run=runId, auction=auctionId, model=modelId, events=events.ToArray() };
            lock (gate) {
                if (stopping) return;
                if (writes.Count >= MaxPending) writes.Dequeue();
                writes.Enqueue(batch);
                // A slow HTTP response must never delay committing the next completed auction.
                if (!writing) {
                    writing = true;
                    ThreadPool.QueueUserWorkItem(WritePending);
                }
            }
        }

        void WritePending(object state) {
            for (;;) {
                Batch next;
                lock (gate) {
                    if (writes.Count == 0) { writing=false; Monitor.PulseAll(gate); return; }
                    next = writes.Dequeue();
                }
                try { Persist(next, next.events); }
                catch (Exception ex) { Report(ex); }
            }
        }

        void Persist(Batch batch, object[] events) {
            string id = Guid.NewGuid().ToString("N");
            var json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            byte[] bytes = Encoding.UTF8.GetBytes(json.Serialize(new {
                schema=1, batch_id=id, install_id=InstallId, app_version=AppPaths.AppVersion,
                run_id=batch.run, auction_id=batch.auction, model_id=batch.model,
                created_utc=DateTime.UtcNow.ToString("O"), events=events
            }));
            if (bytes.Length > 500 * 1024) {
                // Preserve event IDs across fragments of unusually long recovery sessions.
                if (events.Length == 1) throw new InvalidDataException();
                int middle = events.Length / 2;
                Persist(batch, events.Take(middle).ToArray());
                Persist(batch, events.Skip(middle).ToArray());
                return;
            }
            string path = Path.Combine(pending, id + ".json.gz");
            string temp = path + ".tmp";
            // Retry only the uncommitted fragment, keeping its ID and contents stable.
            for (int attempt = 0; ; attempt++) {
                try {
                    Directory.CreateDirectory(pending);
                    using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var gzip = new GZipStream(file, CompressionMode.Compress))
                        gzip.Write(bytes, 0, bytes.Length);
                    File.Move(temp, path);
                    break;
                } catch (Exception ex) {
                    if (attempt >= 2 || !(ex is IOException || ex is UnauthorizedAccessException)) {
                        try { File.Delete(temp); } catch (Exception) { }
                        throw;
                    }
                    Report(ex);
                    Thread.Sleep(50 << attempt);
                }
            }
            try { TrimQueue(); } finally { FlushAsync(); }
        }

        static bool IsBatch(FileInfo file) {
            Guid id;
            return file.Name.Length == 40 && Guid.TryParseExact(file.Name.Substring(0, 32), "N", out id);
        }
        static FileInfo[] Files(string folder) {
            return new DirectoryInfo(folder).GetFiles("*.json.gz").Where(IsBatch)
                .OrderBy(file => file.LastWriteTimeUtc).ThenBy(file => file.Name).ToArray();
        }
        void TrimQueue(string folder = null) {
            var files = Files(folder ?? pending);
            int excess = files.Length - (folder == rejected ? MaxRejected : MaxPending);
            for (int i = 0; excess > 0 && i < files.Length; i++) {
                try { File.Delete(files[i].FullName); excess--; }
                catch (Exception ex) { Report(ex); }
            }
        }
        void Quarantine(FileInfo file) {
            Directory.CreateDirectory(rejected);
            File.Move(file.FullName, Path.Combine(rejected, file.Name));
            TrimQueue(rejected);
        }

        static byte[] ReadBatch(FileInfo file, out byte[] plainUtf8) {
            const int limit = 512 * 1024;
            if (file.Length > limit) throw new InvalidDataException();
            byte[] data = File.ReadAllBytes(file.FullName);
            if (data.Length < 18 || data.Length > limit) throw new InvalidDataException();
            try {
                using (var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress))
                using (var plain = new MemoryStream()) {
                    byte[] block = new byte[8192];
                    int count;
                    while ((count = gzip.Read(block, 0, block.Length)) != 0) {
                        if (plain.Length + count > limit) throw new InvalidDataException();
                        plain.Write(block, 0, count);
                    }
                    if (plain.Length != BitConverter.ToUInt32(data, data.Length-4)) throw new InvalidDataException();
                    plainUtf8 = plain.ToArray();
                    var json = new UTF8Encoding(false, true).GetString(plainUtf8, 0, plainUtf8.Length);
                    var batch = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string,object>;
                    object id, schema, events;
                    if (batch == null || !batch.TryGetValue("batch_id", out id) || (string)id + ".json.gz" != file.Name ||
                        !batch.TryGetValue("schema", out schema) || !Object.Equals(schema, 1) ||
                        !batch.TryGetValue("events", out events) || !(events is object[]) || ((object[])events).Length == 0)
                        throw new InvalidDataException();
                }
            } catch (Exception ex) { throw new InvalidDataException("Invalid telemetry batch", ex); }
            return data;
        }

        static byte[] CompressBundle(List<byte[]> plainItems) {
            byte[] prefix = Encoding.ASCII.GetBytes("{\"schema\":2,\"batches\":[");
            byte[] comma = new byte[] { (byte)',' };
            byte[] suffix = Encoding.ASCII.GetBytes("]}");
            using (var ms = new MemoryStream()) {
                using (var gzip = new GZipStream(ms, CompressionMode.Compress, true)) {
                    gzip.Write(prefix, 0, prefix.Length);
                    for (int i = 0; i < plainItems.Count; i++) {
                        if (i > 0) gzip.Write(comma, 0, 1);
                        gzip.Write(plainItems[i], 0, plainItems[i].Length);
                    }
                    gzip.Write(suffix, 0, suffix.Length);
                }
                return ms.ToArray();
            }
        }

        void FinalizeFile(FileInfo file, bool reject, HashSet<string> quarantine, ref DateTime localRetry) {
            try {
                if (reject) {
                    Quarantine(file);
                    quarantine.Remove(file.Name);
                } else {
                    File.Delete(file.FullName);
                }
            } catch (Exception ex) {
                Report(ex);
                localRetry = DateTime.UtcNow.AddSeconds(5);
            }
        }

        public void FlushAsync() {
            lock (gate) { wake=true; Monitor.PulseAll(gate); }
        }

        void UploadLoop() {
            int backoff = 1000;
            var quarantine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime retryAt = DateTime.MinValue;
            DateTime localRetry = DateTime.MaxValue;
            for (;;) {
                lock (gate) {
                    while (!aborted) {
                        var due = wake ? retryAt : localRetry;
                        if (due < retryAt) due = retryAt;
                        double wait = (due - DateTime.UtcNow).TotalMilliseconds;
                        if (wait <= 0) break;
                        if (stopping && !writing) return;
                        Monitor.Wait(gate, due == DateTime.MaxValue ? Timeout.Infinite : (int)Math.Min(60000, Math.Max(1, wait)));
                    }
                    if (aborted) return;
                    wake=false;
                }
                try {
                    localRetry = DateTime.MaxValue;
                    FileInfo[] files;
                    try { files=Files(pending); }
                    catch (Exception ex) {
                        Report(ex);
                        localRetry = DateTime.UtcNow.AddSeconds(5);
                        continue;
                    }
                    quarantine.IntersectWith(files.Select(f=>f.Name));

                    int index = 0;
                    while (index < files.Length) {
                        lock (gate) if (aborted) return;

                        // Drain already-quarantined files first.
                        if (quarantine.Contains(files[index].Name)) {
                            FinalizeFile(files[index], true, quarantine, ref localRetry);
                            index++;
                            continue;
                        }

                        int remaining = files.Length - index;
                        if (remaining >= BundleThreshold) {
                            var bundleFiles = new List<FileInfo>();
                            var bundleGzip = new List<byte[]>();
                            var bundlePlain = new List<byte[]>();
                            int plainTotal = 32;
                            while (index < files.Length && bundleFiles.Count < MaxBundleBatches) {
                                lock (gate) if (aborted) return;
                                var candidate = files[index];
                                if (quarantine.Contains(candidate.Name)) {
                                    FinalizeFile(candidate, true, quarantine, ref localRetry);
                                    index++;
                                    continue;
                                }
                                byte[] gz = null, pl = null;
                                try {
                                    gz = ReadBatch(candidate, out pl);
                                } catch (InvalidDataException) {
                                    quarantine.Add(candidate.Name);
                                    FinalizeFile(candidate, true, quarantine, ref localRetry);
                                    index++;
                                    continue;
                                } catch (FileNotFoundException) {
                                    index++;
                                    continue;
                                } catch (Exception ex) {
                                    Report(ex);
                                    localRetry = DateTime.UtcNow.AddSeconds(5);
                                    index++;
                                    continue;
                                }
                                if (bundleFiles.Count > 0 && plainTotal + pl.Length + 1 > MaxBundlePlainBytes) break;
                                bundleFiles.Add(candidate);
                                bundleGzip.Add(gz);
                                bundlePlain.Add(pl);
                                plainTotal += pl.Length + 1;
                                index++;
                            }
                            if (bundleFiles.Count >= 2) {
                                byte[] payload = CompressBundle(bundlePlain);
                                if (Send(payload)) {
                                    backoff = 1000;
                                    foreach (var bf in bundleFiles) FinalizeFile(bf, false, quarantine, ref localRetry);
                                    continue;
                                }
                                // Bundle was rejected (400/413/415): fall back to individual sends so only bad items get quarantined.
                                for (int bi = 0; bi < bundleFiles.Count; bi++) {
                                    lock (gate) if (aborted) return;
                                    bool ok = Send(bundleGzip[bi]);
                                    backoff = 1000;
                                    if (!ok) quarantine.Add(bundleFiles[bi].Name);
                                    FinalizeFile(bundleFiles[bi], !ok, quarantine, ref localRetry);
                                }
                                continue;
                            }
                            if (bundleFiles.Count == 1) {
                                bool ok = Send(bundleGzip[0]);
                                backoff = 1000;
                                if (!ok) quarantine.Add(bundleFiles[0].Name);
                                FinalizeFile(bundleFiles[0], !ok, quarantine, ref localRetry);
                            }
                            continue;
                        }

                        var file = files[index++];
                        byte[] data = null, unusedPlain = null;
                        try {
                            data = ReadBatch(file, out unusedPlain);
                        } catch (InvalidDataException) { quarantine.Add(file.Name); }
                        catch (FileNotFoundException) { continue; }
                        catch (Exception ex) {
                            Report(ex);
                            localRetry = DateTime.UtcNow.AddSeconds(5);
                            continue;
                        }
                        if (data != null) {
                            if (!Send(data)) quarantine.Add(file.Name);
                            backoff = 1000;
                        }
                        FinalizeFile(file, quarantine.Contains(file.Name), quarantine, ref localRetry);
                    }
                } catch (Exception ex) {
                    lock (gate) if (aborted) return;
                    Report(ex);
                    retryAt=DateTime.UtcNow.AddMilliseconds(backoff);
                    backoff=Math.Min(300000, backoff * 2);
                    lock (gate) wake=true;
                }
            }
        }

        bool Send(byte[] data) {
            var request = (HttpWebRequest)WebRequest.Create(endpoint);
            request.Method="POST";
            request.ContentType="application/json; charset=utf-8";
            request.Headers["Content-Encoding"]="gzip";
            request.Headers["X-Ingest-Token"]=token;
            request.AllowAutoRedirect=false;
            request.Timeout=request.ReadWriteTimeout=TimeoutMs;
            if (endpoint.IsLoopback) request.Proxy=null;
            request.ContentLength=data.Length;
            lock (gate) {
                if (aborted) throw new OperationCanceledException();
                active=request;
            }
            // Timeout and ReadWriteTimeout alone do not bound the combined upload and response.
            try {
                using (var deadline = new Timer(_ => request.Abort(), null, TimeoutMs, Timeout.Infinite)) {
                    using (var output=request.GetRequestStream()) output.Write(data,0,data.Length);
                    using (var response=(HttpWebResponse)request.GetResponse()) {
                        int code=(int)response.StatusCode;
                        if (code<200 || code>=300) throw new WebException();
                        return true;
                    }
                }
            } catch (WebException ex) {
                var http=ex.Response as HttpWebResponse;
                int status=http==null ? 0 : (int)http.StatusCode;
                if (ex.Response != null) ex.Response.Close();
                if (status==400 || status==413 || status==415) return false;
                throw;
            } finally { lock (gate) active=null; }
        }

        public void StopAndDrain(int timeoutMs = 1500) {
            var elapsed = Stopwatch.StartNew();
            CompetitionCapture[] unfinished;
            lock (gate) {
                if (stopping) return;
                while (captures.Count > 0 && elapsed.ElapsedMilliseconds < timeoutMs)
                    Monitor.Wait(gate, Math.Max(1, timeoutMs-(int)elapsed.ElapsedMilliseconds));
                unfinished = captures.ToArray();
            }
            // Never hold gate while entering a capture: Finish calls EnqueueAuction.
            // A producer that outlives the grace period still has a buffered final auction.
            foreach (var capture in unfinished) {
                try { capture.Finish(); } catch (Exception ex) { Report(ex); }
            }
            lock (gate) {
                stopping=true;
                Monitor.PulseAll(gate);
                // The deadline limits network drain, never discard a queued write on timeout.
                while (writing) Monitor.Wait(gate);
            }
            if (sender == null || sender == Thread.CurrentThread ||
                sender.Join(Math.Max(0, timeoutMs-(int)elapsed.ElapsedMilliseconds))) return;
            HttpWebRequest request;
            lock (gate) { aborted=true; request=active; Monitor.PulseAll(gate); }
            if (request != null) request.Abort();
        }
        public void Dispose() { StopAndDrain(); }
    }
}
