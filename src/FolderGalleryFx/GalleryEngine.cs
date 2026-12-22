using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.VisualBasic.FileIO;

namespace FolderGallery
{
    public sealed class JobState
    {
        public string JobId { get; private set; }
        public string Type { get; private set; }
        public CancellationTokenSource Cts { get; private set; }
        public volatile ProgressEvent Latest;

        public JobState(string type)
        {
            JobId = Guid.NewGuid().ToString("N").Substring(0, 12);
            Type = type;
            Cts = new CancellationTokenSource();
            Latest = new ProgressEvent
            {
                jobId = JobId,
                type = type,
                state = "running",
                stage = "準備中…",
                percent = 0,
                currentPath = ""
            };
        }
    }

    public sealed class GalleryEngine
    {
        public static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".svg", ".ico", ".tif", ".tiff", ".jfif", ".avif", ".heic", ".heif"
        };

        public static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mov", ".webm", ".mkv", ".avi", ".m4v"
        };

        private readonly string _dataRoot;
        private readonly string _indexesDir;
        private readonly string _registryFile;
        private readonly object _regLock = new object();
        private readonly object _idxLock = new object();
        private readonly ConcurrentDictionary<string, LibraryIndex> _memCache = new ConcurrentDictionary<string, LibraryIndex>();
        private readonly ConcurrentDictionary<string, JobState> _jobs = new ConcurrentDictionary<string, JobState>();
        private List<LibrarySummary> _libraries = new List<LibrarySummary>();

        public string DataRoot { get { return _dataRoot; } }
        public ThumbnailService Thumbs { get; private set; }

        public GalleryEngine(string dataRoot)
        {
            _dataRoot = dataRoot;
            _indexesDir = Path.Combine(dataRoot, "indexes");
            _registryFile = Path.Combine(dataRoot, "library.json");
            Directory.CreateDirectory(_dataRoot);
            Directory.CreateDirectory(_indexesDir);
            Thumbs = new ThumbnailService(dataRoot);
            LoadRegistry();
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            ser.RecursionLimit = 32;
            return ser;
        }

        public static string ComputeLibraryId(string normalizedPath)
        {
            string key = normalizedPath.TrimEnd('\\', '/').ToLowerInvariant();
            using (SHA1 sha = SHA1.Create())
            {
                byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                StringBuilder sb = new StringBuilder(12);
                const string hex = "0123456789abcdef";
                for (int i = 0; i < 6; i++)
                {
                    sb.Append(hex[b[i] >> 4]);
                    sb.Append(hex[b[i] & 0xF]);
                }
                return sb.ToString();
            }
        }

        private void LoadRegistry()
        {
            lock (_regLock)
            {
                if (!File.Exists(_registryFile))
                {
                    _libraries = new List<LibrarySummary>();
                    return;
                }
                try
                {
                    string json = File.ReadAllText(_registryFile, Encoding.UTF8);
                    List<LibrarySummary> list = CreateSerializer().Deserialize<List<LibrarySummary>>(json);
                    _libraries = list ?? new List<LibrarySummary>();
                }
                catch
                {
                    _libraries = new List<LibrarySummary>();
                }
            }
        }

        private void SaveRegistry()
        {
            lock (_regLock)
            {
                string tmp = _registryFile + ".tmp";
                File.WriteAllText(tmp, FastJson.SerializeRegistry(_libraries), Encoding.UTF8);
                if (File.Exists(_registryFile)) File.Delete(_registryFile);
                File.Move(tmp, _registryFile);
            }
        }

        public List<LibrarySummary> GetLibraries()
        {
            lock (_regLock)
            {
                return _libraries.OrderByDescending(l => l.scannedAtMs).ToList();
            }
        }

        public LibraryIndex GetIndex(string libId)
        {
            LibraryIndex cached;
            if (_memCache.TryGetValue(libId, out cached)) return cached;

            string path = Path.Combine(_indexesDir, libId + ".json");
            if (!File.Exists(path)) return null;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                LibraryIndex idx = CreateSerializer().Deserialize<LibraryIndex>(json);
                if (idx != null) _memCache[libId] = idx;
                return idx;
            }
            catch
            {
                return null;
            }
        }

        public void SaveIndexAndSummary(LibraryIndex idx)
        {
            lock (_idxLock)
            {
                int imgs = 0, vids = 0;
                long totalBytes = 0;
                HashSet<string> folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (MediaEntry it in idx.items)
                {
                    if (it.kind == "image") imgs++;
                    else vids++;
                    totalBytes += it.size;
                    folders.Add(it.folder ?? "");
                }
                idx.summary.totalFiles = idx.items.Count;
                idx.summary.imageCount = imgs;
                idx.summary.videoCount = vids;
                idx.summary.folderCount = folders.Count;
                idx.summary.totalBytes = totalBytes;

                string idxPath = Path.Combine(_indexesDir, idx.summary.id + ".json");
                string tmpPath = idxPath + ".tmp";
                File.WriteAllText(tmpPath, FastJson.SerializeIndex(idx), Encoding.UTF8);
                if (File.Exists(idxPath)) File.Delete(idxPath);
                File.Move(tmpPath, idxPath);
                _memCache[idx.summary.id] = idx;

                lock (_regLock)
                {
                    _libraries.RemoveAll(l => l.id == idx.summary.id);
                    _libraries.Insert(0, idx.summary);
                    SaveRegistry();
                }
            }
        }

        public bool DeleteLibrary(string libId, bool deleteThumbs)
        {
            LibraryIndex removedIdx;
            _memCache.TryRemove(libId, out removedIdx);
            string path = Path.Combine(_indexesDir, libId + ".json");
            if (File.Exists(path)) { try { File.Delete(path); } catch { } }
            if (deleteThumbs)
            {
                // 背景非同步刪除縮圖資料夾，避免阻塞 DELETE API 回應
                Task.Factory.StartNew(() => Thumbs.DeleteLibraryThumbs(libId), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            lock (_regLock)
            {
                int removed = _libraries.RemoveAll(l => l.id == libId);
                if (removed > 0) SaveRegistry();
                return removed > 0;
            }
        }

        public JobState GetJob(string jobId)
        {
            JobState j;
            return _jobs.TryGetValue(jobId, out j) ? j : null;
        }

        public bool CancelJob(string jobId)
        {
            JobState j;
            if (_jobs.TryGetValue(jobId, out j))
            {
                j.Cts.Cancel();
                return true;
            }
            return false;
        }

        public JobState StartScan(string rawPath, bool prewarmThumbs = true)
        {
            JobState job = new JobState("scan");
            _jobs[job.JobId] = job;
            Task.Factory.StartNew(() => RunScan(job, rawPath, prewarmThumbs), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return job;
        }

        public void GetCacheStatus(string libId, out int total, out int cached, out int uncached)
        {
            total = 0; cached = 0; uncached = 0;
            LibraryIndex idx = GetIndex(libId);
            if (idx == null) return;
            total = idx.items.Count;
            int c = 0;
            foreach (MediaEntry it in idx.items)
            {
                if (Thumbs.IsCached(libId, it.relPath, it.size, it.mtimeMs)) c++;
            }
            cached = c;
            uncached = total - c;
        }

        private void RunScan(JobState job, string rawPath, bool prewarmThumbs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            CancellationToken ct = job.Cts.Token;
            try
            {
                string fullRoot = Path.GetFullPath(rawPath.Trim().Trim('"')).TrimEnd('\\', '/');
                if (fullRoot.Length == 2 && fullRoot[1] == ':') fullRoot += "\\";
                if (!Directory.Exists(fullRoot))
                {
                    job.Latest = new ProgressEvent
                    {
                        jobId = job.JobId, type = "scan", state = "error", stage = "找不到資料夾",
                        currentPath = rawPath, elapsedSec = sw.Elapsed.TotalSeconds, error = "資料夾不存在：" + rawPath
                    };
                    return;
                }

                string libId = ComputeLibraryId(fullRoot);
                string libName = Path.GetFileName(fullRoot.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(libName)) libName = fullRoot;

                job.Latest = new ProgressEvent
                {
                    jobId = job.JobId, type = "scan", state = "running", stage = "階段 1/3：探索資料夾結構…",
                    percent = 2, currentPath = fullRoot, elapsedSec = sw.Elapsed.TotalSeconds, libraryId = libId
                };

                List<string> allDirs = new List<string>(256);
                allDirs.Add(fullRoot);
                Queue<string> dirQueue = new Queue<string>();
                dirQueue.Enqueue(fullRoot);

                while (dirQueue.Count > 0 && !ct.IsCancellationRequested)
                {
                    string cur = dirQueue.Dequeue();
                    try
                    {
                        foreach (string sub in Directory.EnumerateDirectories(cur))
                        {
                            try
                            {
                                FileAttributes attr = File.GetAttributes(sub);
                                if ((attr & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                            }
                            catch { continue; }
                            allDirs.Add(sub);
                            dirQueue.Enqueue(sub);
                            if (allDirs.Count % 25 == 0)
                            {
                                double p1 = Math.Min(14.5, 2 + Math.Log10(allDirs.Count + 1) * 4.5);
                                job.Latest = new ProgressEvent
                                {
                                    jobId = job.JobId, type = "scan", state = "running",
                                    stage = "階段 1/3：探索資料夾（已發現 " + allDirs.Count + " 個）…",
                                    percent = p1, doneUnits = allDirs.Count, currentPath = sub,
                                    elapsedSec = sw.Elapsed.TotalSeconds, libraryId = libId
                                };
                            }
                        }
                    }
                    catch { }
                }

                int totalDirs = Math.Max(1, allDirs.Count);
                job.Latest = new ProgressEvent
                {
                    jobId = job.JobId, type = "scan", state = "running",
                    stage = "階段 2/3：平行掃描 " + totalDirs + " 個資料夾…",
                    percent = 15, totalUnits = totalDirs, currentPath = fullRoot,
                    elapsedSec = sw.Elapsed.TotalSeconds, libraryId = libId
                };

                ConcurrentBag<MediaEntry> bag = new ConcurrentBag<MediaEntry>();
                int doneDirs = 0;
                int imgCnt = 0;
                int vidCnt = 0;
                long totalBytes = 0;

                ParallelOptions pOpts = new ParallelOptions();
                pOpts.MaxDegreeOfParallelism = Math.Max(4, Math.Min(16, Environment.ProcessorCount));

                Parallel.ForEach(allDirs, pOpts, dir =>
                {
                    if (ct.IsCancellationRequested) return;
                    string relFolder = GetRelativePath(fullRoot, dir);
                    try
                    {
                        DirectoryInfo di = new DirectoryInfo(dir);
                        foreach (FileInfo fi in di.EnumerateFiles("*"))
                        {
                            if (ct.IsCancellationRequested) break;
                            if ((fi.Attributes & FileAttributes.System) != 0) continue;
                            string ext = fi.Extension;
                            if (string.IsNullOrEmpty(ext)) continue;

                            string kind = null;
                            if (ImageExts.Contains(ext)) kind = "image";
                            else if (VideoExts.Contains(ext)) kind = "video";
                            if (kind == null) continue;

                            string relPath = string.IsNullOrEmpty(relFolder) ? fi.Name : relFolder + "/" + fi.Name;
                            long size = fi.Length;
                            long mtimeMs = ToUnixMs(fi.LastWriteTimeUtc);

                            bag.Add(new MediaEntry
                            {
                                relPath = relPath,
                                folder = relFolder,
                                name = fi.Name,
                                ext = ext.TrimStart('.').ToLowerInvariant(),
                                kind = kind,
                                size = size,
                                mtimeMs = mtimeMs
                            });
                            Interlocked.Add(ref totalBytes, size);
                            if (kind == "image") Interlocked.Increment(ref imgCnt);
                            else Interlocked.Increment(ref vidCnt);
                        }
                    }
                    catch { }

                    int done = Interlocked.Increment(ref doneDirs);
                    double pct = 15.0 + (done / (double)totalDirs) * 79.0;
                    job.Latest = new ProgressEvent
                    {
                        jobId = job.JobId, type = "scan", state = "running",
                        stage = "階段 2/3：掃描中（" + done + " / " + totalDirs + " 個資料夾）",
                        percent = Math.Round(pct, 1), doneUnits = done, totalUnits = totalDirs,
                        foundFiles = imgCnt + vidCnt, imageCount = imgCnt, videoCount = vidCnt,
                        currentPath = string.IsNullOrEmpty(relFolder) ? libName : relFolder,
                        elapsedSec = sw.Elapsed.TotalSeconds, libraryId = libId
                    };
                });

                bool cancelled = ct.IsCancellationRequested;
                job.Latest = new ProgressEvent
                {
                    jobId = job.JobId, type = "scan", state = "running",
                    stage = "階段 3/3：建立並儲存本機索引…", percent = 95,
                    doneUnits = doneDirs, totalUnits = totalDirs, foundFiles = bag.Count,
                    imageCount = imgCnt, videoCount = vidCnt, currentPath = "寫入索引檔…",
                    elapsedSec = sw.Elapsed.TotalSeconds, libraryId = libId
                };

                List<MediaEntry> items = bag.OrderBy(i => i.folder, StringComparer.OrdinalIgnoreCase)
                                            .ThenBy(i => i.name, StringComparer.OrdinalIgnoreCase)
                                            .ToList();

                LibrarySummary summary = new LibrarySummary
                {
                    id = libId,
                    name = libName,
                    rootPath = fullRoot,
                    totalFiles = items.Count,
                    imageCount = imgCnt,
                    videoCount = vidCnt,
                    folderCount = items.Select(i => i.folder).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    totalBytes = totalBytes,
                    scannedAtMs = ToUnixMs(DateTime.UtcNow),
                    lastScanSec = Math.Round(sw.Elapsed.TotalSeconds, 3)
                };

                LibraryIndex idx = new LibraryIndex { summary = summary, items = items };
                if (items.Count > 0 || !cancelled) SaveIndexAndSummary(idx);

                if (prewarmThumbs && !cancelled && items.Count > 0)
                {
                    RunOrderedTurboPrewarm(job, libId, fullRoot, items, imgCnt, vidCnt, 32.0, 68.0, sw, ct);
                    cancelled = ct.IsCancellationRequested;
                }

                job.Latest = new ProgressEvent
                {
                    jobId = job.JobId, type = "scan",
                    state = cancelled ? "cancelled" : "done",
                    stage = cancelled ? "已取消（已儲存索引與已完成縮圖）" : "掃描與縮圖快取全部完成",
                    percent = 100.0, doneUnits = doneDirs, totalUnits = totalDirs,
                    foundFiles = items.Count, imageCount = imgCnt, videoCount = vidCnt,
                    currentPath = fullRoot, elapsedSec = Math.Round(sw.Elapsed.TotalSeconds, 3), libraryId = libId
                };
            }
            catch (Exception ex)
            {
                job.Latest = new ProgressEvent
                {
                    jobId = job.JobId, type = "scan", state = "error", stage = "掃描發生錯誤",
                    currentPath = rawPath, elapsedSec = sw.Elapsed.TotalSeconds, error = ex.Message
                };
            }
        }

        public JobState StartPrewarmThumbs(string libId)
        {
            JobState job = new JobState("prewarm");
            _jobs[job.JobId] = job;
            Task.Factory.StartNew(() => RunPrewarm(job, libId), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return job;
        }

        private void RunOrderedTurboPrewarm(JobState job, string libId, string rootPath, List<MediaEntry> items, int imgCnt, int vidCnt, double pctStart, double pctSpan, Stopwatch sw, CancellationToken ct)
        {
            int total = items.Count;
            if (total == 0) return;

            Thumbs.EnsureLibSubdirs(libId);
            int nextIdx = -1;
            int done = 0;
            int generated = 0;
            long lastReportTicks = 0;
            int workerCount = Math.Min(total, Thumbs.MaxBgWorkers);

            job.Latest = new ProgressEvent
            {
                jobId = job.JobId, type = job.Type, state = "running",
                stage = "預先產生縮圖（0 / " + total + " 張）…",
                percent = Math.Round(pctStart, 1), doneUnits = 0, totalUnits = total,
                foundFiles = total, imageCount = imgCnt, videoCount = vidCnt,
                currentPath = "啟動 " + workerCount + " 執行緒極速預建…",
                elapsedSec = sw.Elapsed.TotalSeconds, libraryId = libId
            };

            Thread[] workers = new Thread[workerCount];
            for (int w = 0; w < workerCount; w++)
            {
                Thread t = new Thread((ThreadStart)delegate
                {
                    while (!ct.IsCancellationRequested)
                    {
                        // 前景正在載入或捲動圖片時短暫禮讓，確保看圖永遠即時
                        int yieldGuard = 0;
                        while (Thumbs.HasForegroundActivity && !ct.IsCancellationRequested && yieldGuard++ < 15)
                            Thread.Sleep(6);

                        // 由前往後嚴格依序派工，讓排在最前面的圖片優先完成可立刻觀看
                        int idx = Interlocked.Increment(ref nextIdx);
                        if (idx >= total) break;

                        MediaEntry item = items[idx];
                        string fullPath = Path.Combine(rootPath, item.relPath.Replace('/', Path.DirectorySeparatorChar));
                        if (Thumbs.GenerateSyncFast(libId, fullPath, item.relPath, item.size, item.mtimeMs, true))
                            Interlocked.Increment(ref generated);

                        int d = Interlocked.Increment(ref done);
                        long nowTicks = sw.ElapsedMilliseconds;
                        long prevTicks = Volatile.Read(ref lastReportTicks);
                        if (d == total || (nowTicks - prevTicks >= 100 && Interlocked.CompareExchange(ref lastReportTicks, nowTicks, prevTicks) == prevTicks))
                        {
                            double pct = pctStart + (d / (double)total) * pctSpan;
                            job.Latest = new ProgressEvent
                            {
                                jobId = job.JobId, type = job.Type, state = "running",
                                stage = "極速預建縮圖（" + d + " / " + total + " 張，新建 " + generated + " 張）",
                                percent = Math.Round(pct, 1), doneUnits = d, totalUnits = total,
                                foundFiles = total, imageCount = imgCnt, videoCount = vidCnt,
                                currentPath = item.relPath, elapsedSec = Math.Round(sw.Elapsed.TotalSeconds, 1), libraryId = libId
                            };
                        }
                    }
                });
                t.IsBackground = true;
                t.Priority = ThreadPriority.BelowNormal;
                t.Start();
                workers[w] = t;
            }
            for (int w = 0; w < workerCount; w++) workers[w].Join();
        }

        private void RunPrewarm(JobState job, string libId)
        {
            Stopwatch sw = Stopwatch.StartNew();
            CancellationToken ct = job.Cts.Token;
            try
            {
                LibraryIndex idx = GetIndex(libId);
                if (idx == null)
                {
                    job.Latest = new ProgressEvent { jobId = job.JobId, type = "prewarm", state = "error", stage = "找不到索引", error = "找不到此資料夾索引" };
                    return;
                }
                int total = idx.items.Count;
                if (total == 0)
                {
                    job.Latest = new ProgressEvent { jobId = job.JobId, type = "prewarm", state = "done", stage = "沒有可建立縮圖的檔案", percent = 100, libraryId = libId };
                    return;
                }

                RunOrderedTurboPrewarm(job, libId, idx.summary.rootPath, idx.items, idx.summary.imageCount, idx.summary.videoCount, 0.0, 100.0, sw, ct);

                bool cancelled = ct.IsCancellationRequested;
                int finalDone = job.Latest.doneUnits;
                job.Latest = new ProgressEvent
                {
                    jobId = job.JobId, type = "prewarm",
                    state = cancelled ? "cancelled" : "done",
                    stage = cancelled ? ("已取消（完成 " + finalDone + " / " + total + "）") : ("縮圖快取建立完成（共 " + total + " 張）"),
                    percent = cancelled ? Math.Round((finalDone / (double)total) * 100.0, 1) : 100.0,
                    doneUnits = cancelled ? finalDone : total, totalUnits = total, foundFiles = total,
                    imageCount = idx.summary.imageCount, videoCount = idx.summary.videoCount,
                    currentPath = "", elapsedSec = Math.Round(sw.Elapsed.TotalSeconds, 1), libraryId = libId
                };
            }
            catch (Exception ex)
            {
                job.Latest = new ProgressEvent
                {
                    jobId = job.JobId, type = "prewarm", state = "error", stage = "建立縮圖失敗",
                    elapsedSec = sw.Elapsed.TotalSeconds, libraryId = libId, error = ex.Message
                };
            }
        }

        /* ---------- 檔案總管操作（刪除至資源回收筒、重新命名、複製／剪下／貼上、編輯存檔） ---------- */
        public static long ToUnixMs(DateTime utc)
        {
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (long)(utc.ToUniversalTime() - epoch).TotalMilliseconds;
        }

        public static string GetRelativePath(string root, string fullPath)
        {
            string r = Path.GetFullPath(root).TrimEnd('\\', '/');
            string p = Path.GetFullPath(fullPath).TrimEnd('\\', '/');
            if (string.Equals(r, p, StringComparison.OrdinalIgnoreCase)) return "";
            if (p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))
                return p.Substring(r.Length + 1).Replace('\\', '/');
            return Path.GetFileName(p);
        }

        public static string MakeUniquePath(string desiredPath)
        {
            if (!File.Exists(desiredPath)) return desiredPath;
            string dir = Path.GetDirectoryName(desiredPath);
            string stem = Path.GetFileNameWithoutExtension(desiredPath);
            string ext = Path.GetExtension(desiredPath);
            for (int i = 1; i < 10000; i++)
            {
                string cand = Path.Combine(dir, stem + "_" + i + ext);
                if (!File.Exists(cand)) return cand;
            }
            return Path.Combine(dir, stem + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
        }

        public int DeleteFilesToRecycleBin(string libId, List<string> relPaths, out List<string> errors)
        {
            errors = new List<string>();
            LibraryIndex idx = GetIndex(libId);
            if (idx == null) { errors.Add("找不到索引"); return 0; }

            HashSet<string> removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string rel in relPaths)
            {
                string full = Path.Combine(idx.summary.rootPath, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full)) { removed.Add(rel); continue; }
                try
                {
                    FileSystem.DeleteFile(full, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                    removed.Add(rel);
                }
                catch (Exception ex) { errors.Add(Path.GetFileName(full) + ": " + ex.Message); }
            }
            if (removed.Count > 0)
            {
                idx.items.RemoveAll(it => removed.Contains(it.relPath));
                SaveIndexAndSummary(idx);
            }
            return removed.Count;
        }

        public string RenameFile(string libId, string relPath, string newName, out string error)
        {
            error = null;
            LibraryIndex idx = GetIndex(libId);
            if (idx == null) { error = "找不到索引"; return null; }

            string clean = (newName ?? "").Trim();
            if (string.IsNullOrEmpty(clean) || clean.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = "檔名無效或包含不允許的字元";
                return null;
            }
            string fullOld = Path.Combine(idx.summary.rootPath, relPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullOld)) { error = "找不到原始檔案"; return null; }

            string dir = Path.GetDirectoryName(fullOld);
            if (string.IsNullOrEmpty(Path.GetExtension(clean)))
                clean += Path.GetExtension(fullOld);

            string fullNew = Path.Combine(dir, clean);
            if (!string.Equals(fullOld, fullNew, StringComparison.OrdinalIgnoreCase) && File.Exists(fullNew))
            {
                error = "同資料夾已存在相同檔名";
                return null;
            }
            File.Move(fullOld, fullNew);
            FileInfo fi = new FileInfo(fullNew);
            string newRel = GetRelativePath(idx.summary.rootPath, fullNew);
            string newFolder = GetRelativePath(idx.summary.rootPath, dir);

            MediaEntry entry = idx.items.FirstOrDefault(it => string.Equals(it.relPath, relPath, StringComparison.OrdinalIgnoreCase));
            if (entry != null)
            {
                entry.relPath = newRel;
                entry.folder = newFolder;
                entry.name = fi.Name;
                entry.ext = fi.Extension.TrimStart('.').ToLowerInvariant();
                entry.mtimeMs = ToUnixMs(fi.LastWriteTimeUtc);
                entry.size = fi.Length;
                SaveIndexAndSummary(idx);
            }
            return newRel;
        }

        public int PasteFiles(string targetLibId, string targetFolderRel, List<string> srcFullPaths, bool move, out List<string> errors)
        {
            errors = new List<string>();
            LibraryIndex idx = GetIndex(targetLibId);
            if (idx == null) { errors.Add("找不到目標索引"); return 0; }

            string dstDir = string.IsNullOrEmpty(targetFolderRel)
                ? idx.summary.rootPath
                : Path.Combine(idx.summary.rootPath, targetFolderRel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(dstDir);

            int okCount = 0;
            HashSet<string> existing = new HashSet<string>(idx.items.Select(i => i.relPath), StringComparer.OrdinalIgnoreCase);

            foreach (string src in srcFullPaths)
            {
                if (string.IsNullOrWhiteSpace(src) || !File.Exists(src)) continue;
                try
                {
                    string ext = Path.GetExtension(src);
                    string kind = ImageExts.Contains(ext) ? "image" : (VideoExts.Contains(ext) ? "video" : null);
                    string target = MakeUniquePath(Path.Combine(dstDir, Path.GetFileName(src)));
                    if (move)
                    {
                        if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                            continue;
                        File.Move(src, target);
                    }
                    else
                    {
                        File.Copy(src, target, false);
                    }
                    okCount++;

                    if (kind != null)
                    {
                        FileInfo fi = new FileInfo(target);
                        string newRel = GetRelativePath(idx.summary.rootPath, target);
                        string relFolder = GetRelativePath(idx.summary.rootPath, dstDir);
                        if (!existing.Contains(newRel))
                        {
                            idx.items.Add(new MediaEntry
                            {
                                relPath = newRel,
                                folder = relFolder,
                                name = fi.Name,
                                ext = fi.Extension.TrimStart('.').ToLowerInvariant(),
                                kind = kind,
                                size = fi.Length,
                                mtimeMs = ToUnixMs(fi.LastWriteTimeUtc)
                            });
                            existing.Add(newRel);
                        }
                    }

                    // If moving a file that belonged to an indexed library, remove old entry
                    if (move)
                    {
                        foreach (LibrarySummary ls in GetLibraries())
                        {
                            if (src.StartsWith(ls.rootPath.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(Path.GetDirectoryName(src), ls.rootPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                            {
                                LibraryIndex srcIdx = GetIndex(ls.id);
                                if (srcIdx != null)
                                {
                                    string oldRel = GetRelativePath(ls.rootPath, src);
                                    int r = srcIdx.items.RemoveAll(it => string.Equals(it.relPath, oldRel, StringComparison.OrdinalIgnoreCase));
                                    if (r > 0 && ls.id != targetLibId) SaveIndexAndSummary(srcIdx);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { errors.Add(Path.GetFileName(src) + ": " + ex.Message); }
            }
            if (okCount > 0) SaveIndexAndSummary(idx);
            return okCount;
        }

        public string SaveEditedImage(string libId, string targetFullPath, byte[] bytes, out string error)
        {
            error = null;
            try
            {
                string dir = Path.GetDirectoryName(targetFullPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(targetFullPath, bytes);

                LibraryIndex idx = GetIndex(libId);
                if (idx != null && targetFullPath.StartsWith(idx.summary.rootPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    FileInfo fi = new FileInfo(targetFullPath);
                    string rel = GetRelativePath(idx.summary.rootPath, targetFullPath);
                    string folder = GetRelativePath(idx.summary.rootPath, dir);
                    string ext = fi.Extension.TrimStart('.').ToLowerInvariant();
                    MediaEntry old = idx.items.FirstOrDefault(i => string.Equals(i.relPath, rel, StringComparison.OrdinalIgnoreCase));
                    if (old != null)
                    {
                        old.size = fi.Length;
                        old.mtimeMs = ToUnixMs(fi.LastWriteTimeUtc);
                    }
                    else
                    {
                        idx.items.Add(new MediaEntry
                        {
                            relPath = rel,
                            folder = folder,
                            name = fi.Name,
                            ext = ext,
                            kind = "image",
                            size = fi.Length,
                            mtimeMs = ToUnixMs(fi.LastWriteTimeUtc)
                        });
                    }
                    SaveIndexAndSummary(idx);
                }
                return targetFullPath;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }
    }
}
