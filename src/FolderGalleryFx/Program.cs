using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace FolderGallery
{
    internal static class Program
    {
        private static string _appUrl = "";
        private static string _dataDir = "";
        private static GalleryEngine _engine;
        private static NotifyIcon _tray;
        private static byte[] _htmlGzBytes;
        private static byte[] _iconBytes;
        private static HttpListener _listener;
        private static volatile bool _running = true;

        [STAThread]
        private static void Main(string[] args)
        {
            ThreadPool.SetMinThreads(64, 64);

            bool headless = false;
            int requestedPort = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--headless", StringComparison.OrdinalIgnoreCase))
                    headless = true;
                else if (string.Equals(args[i], "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    int.TryParse(args[i + 1], out requestedPort);
            }

            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            string exeDir = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
            _dataDir = Path.Combine(exeDir, "data");
            Directory.CreateDirectory(_dataDir);
            string portFile = Path.Combine(_dataDir, "running_url.txt");

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\BenViewKing_SingleInstance", out createdNew))
            {
                if (!createdNew && !headless)
                {
                    if (File.Exists(portFile))
                    {
                        string existingUrl = File.ReadAllText(portFile).Trim();
                        if (!string.IsNullOrEmpty(existingUrl))
                        {
                            LaunchAppWindow(existingUrl);
                            return;
                        }
                    }
                }

                int port = requestedPort > 0 ? requestedPort : PickAvailablePort(51847);
                _appUrl = "http://127.0.0.1:" + port;
                _engine = new GalleryEngine(_dataDir);

                _htmlGzBytes = LoadEmbeddedBytes("FolderGallery.index.html.gz");
                _iconBytes = LoadEmbeddedBytes("FolderGallery.app.ico");

                _listener = new HttpListener();
                _listener.Prefixes.Add(_appUrl + "/");
                _listener.Start();
                File.WriteAllText(portFile, _appUrl);

                Thread serverThread = new Thread(ListenLoop);
                serverThread.IsBackground = true;
                serverThread.Start();

                if (headless)
                {
                    Console.WriteLine("READY " + _appUrl);
                    while (_running) Thread.Sleep(150);
                    try { _listener.Stop(); } catch { }
                    _engine.Thumbs.Dispose();
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                ContextMenuStrip menu = new ContextMenuStrip();
                menu.Items.Add("開啟看圖王", null, delegate { LaunchAppWindow(_appUrl); });
                menu.Items.Add("開啟索引與快取資料夾", null, delegate
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _dataDir + "\"") { UseShellExecute = true });
                });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("結束程式", null, delegate
                {
                    _running = false;
                    if (_tray != null) _tray.Visible = false;
                    try { File.Delete(portFile); } catch { }
                    try { _listener.Stop(); } catch { }
                    _engine.Thumbs.Dispose();
                    Application.Exit();
                });

                _tray = new NotifyIcon
                {
                    Icon = LoadTrayIcon(_iconBytes),
                    Text = "看圖王 v3.2（點擊開啟）",
                    ContextMenuStrip = menu,
                    Visible = true
                };
                _tray.DoubleClick += delegate { LaunchAppWindow(_appUrl); };

                LaunchAppWindow(_appUrl);
                Application.Run();
            }
        }

        private static void ListenLoop()
        {
            while (_running && _listener != null && _listener.IsListening)
            {
                try
                {
                    HttpListenerContext ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(delegate { HandleRequest(ctx); });
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private static JavaScriptSerializer NewJson()
        {
            JavaScriptSerializer s = new JavaScriptSerializer();
            s.MaxJsonLength = int.MaxValue;
            return s;
        }

        private static void WriteJson(HttpListenerResponse res, string json, int status = 200)
        {
            byte[] buf = Encoding.UTF8.GetBytes(json);
            res.StatusCode = status;
            res.ContentType = "application/json; charset=utf-8";
            res.ContentLength64 = buf.Length;
            res.OutputStream.Write(buf, 0, buf.Length);
            res.OutputStream.Close();
        }

        private static Dictionary<string, object> ReadJsonBody(HttpListenerRequest req)
        {
            using (StreamReader sr = new StreamReader(req.InputStream, Encoding.UTF8))
            {
                string body = sr.ReadToEnd();
                if (string.IsNullOrWhiteSpace(body)) return new Dictionary<string, object>();
                return NewJson().Deserialize<Dictionary<string, object>>(body) ?? new Dictionary<string, object>();
            }
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool defVal = false)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                if (v is bool) return (bool)v;
                bool b;
                if (bool.TryParse(v.ToString(), out b)) return b;
            }
            return defVal;
        }

        private static List<string> GetStrList(Dictionary<string, object> d, string key)
        {
            List<string> res = new List<string>();
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return res;
            System.Collections.IEnumerable arr = v as System.Collections.IEnumerable;
            if (arr != null && !(v is string))
            {
                foreach (object item in arr)
                {
                    if (item != null) res.Add(item.ToString());
                }
            }
            return res;
        }

        private static void HandleRequest(HttpListenerContext ctx)
        {
            HttpListenerRequest req = ctx.Request;
            HttpListenerResponse res = ctx.Response;
            try
            {
                string path = req.Url.AbsolutePath;
                string method = req.HttpMethod.ToUpperInvariant();

                if (method == "GET" && path == "/")
                {
                    res.StatusCode = 200;
                    res.ContentType = "text/html; charset=utf-8";
                    string ae = req.Headers["Accept-Encoding"] ?? "";
                    if (ae.IndexOf("gzip", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        res.Headers["Content-Encoding"] = "gzip";
                        res.ContentLength64 = _htmlGzBytes.Length;
                        res.OutputStream.Write(_htmlGzBytes, 0, _htmlGzBytes.Length);
                    }
                    else
                    {
                        using (MemoryStream ms = new MemoryStream(_htmlGzBytes))
                        using (GZipStream gz = new GZipStream(ms, CompressionMode.Decompress))
                        using (MemoryStream outMs = new MemoryStream())
                        {
                            gz.CopyTo(outMs);
                            byte[] raw = outMs.ToArray();
                            res.ContentLength64 = raw.Length;
                            res.OutputStream.Write(raw, 0, raw.Length);
                        }
                    }
                    res.OutputStream.Close();
                    return;
                }

                if (method == "GET" && path == "/favicon.ico")
                {
                    res.StatusCode = 200;
                    res.ContentType = "image/x-icon";
                    res.Headers["Cache-Control"] = "public, max-age=86400";
                    res.ContentLength64 = _iconBytes.Length;
                    res.OutputStream.Write(_iconBytes, 0, _iconBytes.Length);
                    res.OutputStream.Close();
                    return;
                }

                if (method == "GET" && path == "/api/ping")
                {
                    StringBuilder sb = new StringBuilder();
                    sb.Append("{\"ok\":true,\"version\":\"3.5.0\",\"name\":\"看圖王\",\"runtime\":\"netfx48\",\"url\":");
                    FastJson.AppendEscaped(sb, _appUrl);
                    sb.Append(",\"dataDir\":");
                    FastJson.AppendEscaped(sb, _dataDir);
                    sb.Append('}');
                    WriteJson(res, sb.ToString());
                    return;
                }

                if (method == "GET" && path == "/api/libraries/cache-summary")
                {
                    List<LibrarySummary> libs = _engine.GetLibraries();
                    StringBuilder sb = new StringBuilder();
                    sb.Append('{');
                    for (int i = 0; i < libs.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        int tot, cch, unc;
                        _engine.GetCacheStatus(libs[i].id, out tot, out cch, out unc);
                        FastJson.AppendEscaped(sb, libs[i].id);
                        sb.Append(":{\"total\":").Append(tot).Append(",\"cached\":").Append(cch).Append(",\"uncached\":").Append(unc).Append('}');
                    }
                    sb.Append('}');
                    WriteJson(res, sb.ToString());
                    return;
                }

                if (method == "GET" && path == "/api/libraries")
                {
                    WriteJson(res, FastJson.SerializeRegistry(_engine.GetLibraries()));
                    return;
                }

                if (path.StartsWith("/api/libraries/"))
                {
                    string rest = path.Substring("/api/libraries/".Length);
                    if (rest.EndsWith("/cache-status") && method == "GET")
                    {
                        string libId = Uri.UnescapeDataString(rest.Substring(0, rest.Length - "/cache-status".Length));
                        int tot, cch, unc;
                        _engine.GetCacheStatus(libId, out tot, out cch, out unc);
                        WriteJson(res, "{\"total\":" + tot + ",\"cached\":" + cch + ",\"uncached\":" + unc + "}");
                        return;
                    }
                    if (rest.EndsWith("/prewarm") && method == "POST")
                    {
                        string libId = Uri.UnescapeDataString(rest.Substring(0, rest.Length - "/prewarm".Length));
                        JobState job = _engine.StartPrewarmThumbs(libId);
                        WriteJson(res, "{\"jobId\":\"" + job.JobId + "\"}");
                        return;
                    }
                    string id = Uri.UnescapeDataString(rest);
                    if (method == "GET")
                    {
                        _engine.Thumbs.EnterForeground();
                        try
                        {
                            LibraryIndex idx = _engine.GetIndex(id);
                            if (idx == null) WriteJson(res, FastJson.ErrorJson("索引不存在"), 404);
                            else WriteJson(res, FastJson.SerializeIndex(idx));
                        }
                        finally { _engine.Thumbs.LeaveForeground(); }
                        return;
                    }
                    if (method == "DELETE")
                    {
                        bool thumbs = req.QueryString["thumbs"] != "false";
                        bool ok = _engine.DeleteLibrary(id, thumbs);
                        if (ok) WriteJson(res, FastJson.OkJson());
                        else WriteJson(res, FastJson.ErrorJson("找不到索引"), 404);
                        return;
                    }
                }

                if (method == "POST" && path == "/api/pick-folder")
                {
                    string selected = PickFolderNative();
                    StringBuilder sb = new StringBuilder();
                    sb.Append("{\"path\":");
                    if (selected == null) sb.Append("null");
                    else FastJson.AppendEscaped(sb, selected);
                    sb.Append('}');
                    WriteJson(res, sb.ToString());
                    return;
                }

                if (method == "POST" && path == "/api/scan")
                {
                    Dictionary<string, object> d = ReadJsonBody(req);
                    string p = GetStr(d, "path");
                    bool prewarm = GetBool(d, "prewarm", true);
                    if (string.IsNullOrWhiteSpace(p)) { WriteJson(res, FastJson.ErrorJson("請提供資料夾路徑"), 400); return; }
                    JobState job = _engine.StartScan(p, prewarm);
                    WriteJson(res, "{\"jobId\":\"" + job.JobId + "\"}");
                    return;
                }

                if (path.StartsWith("/api/jobs/"))
                {
                    string rest = path.Substring("/api/jobs/".Length);
                    if (rest.EndsWith("/cancel") && method == "POST")
                    {
                        string jid = rest.Substring(0, rest.Length - "/cancel".Length);
                        WriteJson(res, _engine.CancelJob(jid) ? FastJson.OkJson() : "{\"ok\":false}");
                        return;
                    }
                    if (rest.EndsWith("/events") && method == "GET")
                    {
                        string jid = rest.Substring(0, rest.Length - "/events".Length);
                        JobState job = _engine.GetJob(jid);
                        if (job == null) { res.StatusCode = 404; res.Close(); return; }

                        res.StatusCode = 200;
                        res.ContentType = "text/event-stream; charset=utf-8";
                        res.Headers["Cache-Control"] = "no-cache";
                        res.SendChunked = true;

                        ProgressEvent lastSent = null;
                        while (_running)
                        {
                            ProgressEvent cur = job.Latest;
                            if (!object.ReferenceEquals(cur, lastSent))
                            {
                                lastSent = cur;
                                byte[] line = Encoding.UTF8.GetBytes("data: " + FastJson.SerializeProgress(cur) + "\n\n");
                                try
                                {
                                    res.OutputStream.Write(line, 0, line.Length);
                                    res.OutputStream.Flush();
                                }
                                catch { break; }
                                if (cur.state == "done" || cur.state == "cancelled" || cur.state == "error") break;
                            }
                            Thread.Sleep(50);
                        }
                        try { res.OutputStream.Close(); } catch { }
                        return;
                    }
                    if (method == "GET")
                    {
                        JobState job = _engine.GetJob(rest);
                        if (job == null) WriteJson(res, FastJson.ErrorJson("找不到工作"), 404);
                        else WriteJson(res, FastJson.SerializeProgress(job.Latest));
                        return;
                    }
                }

                if (method == "GET" && path.StartsWith("/api/thumb/"))
                {
                    _engine.Thumbs.EnterForeground();
                    try
                    {
                        string[] parts = path.Substring("/api/thumb/".Length).Split('/');
                        int index;
                        if (parts.Length == 2 && int.TryParse(parts[1], out index))
                        {
                            string libId = Uri.UnescapeDataString(parts[0]);
                            LibraryIndex idx = _engine.GetIndex(libId);
                            if (idx != null && index >= 0 && index < idx.items.Count)
                            {
                                MediaEntry item = idx.items[index];
                                // 快取命中快車道：O(1) 記憶體檢查後直接從磁碟秒回
                                string directCache;
                                if (_engine.Thumbs.TryGetCachedPathFast(libId, item.relPath, item.size, item.mtimeMs, out directCache))
                                {
                                    res.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
                                    ServeFile(req, res, directCache, "image/jpeg", false);
                                    return;
                                }
                                string fullPath = Path.Combine(idx.summary.rootPath, item.relPath.Replace('/', Path.DirectorySeparatorChar));
                                if (File.Exists(fullPath))
                                {
                                    string thumbPath = _engine.Thumbs.GetOrCreateAsync(libId, fullPath, item.relPath, item.size, item.mtimeMs, false).GetAwaiter().GetResult();
                                    if (thumbPath != null && File.Exists(thumbPath))
                                    {
                                        res.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
                                        ServeFile(req, res, thumbPath, "image/jpeg", false);
                                        return;
                                    }
                                    if (item.kind == "image")
                                    {
                                        ServeFile(req, res, fullPath, GetMimeType(item.ext), false);
                                        return;
                                    }
                                }
                            }
                        }
                        res.StatusCode = 404;
                        res.Close();
                        return;
                    }
                    finally { _engine.Thumbs.LeaveForeground(); }
                }

                if (method == "GET" && path.StartsWith("/api/file/"))
                {
                    _engine.Thumbs.EnterForeground();
                    try
                    {
                        string[] parts = path.Substring("/api/file/".Length).Split('/');
                        int index;
                        if (parts.Length == 2 && int.TryParse(parts[1], out index))
                        {
                            string libId = Uri.UnescapeDataString(parts[0]);
                            LibraryIndex idx = _engine.GetIndex(libId);
                            if (idx != null && index >= 0 && index < idx.items.Count)
                            {
                                MediaEntry item = idx.items[index];
                                string fullPath = Path.Combine(idx.summary.rootPath, item.relPath.Replace('/', Path.DirectorySeparatorChar));
                                if (File.Exists(fullPath))
                                {
                                    ServeFile(req, res, fullPath, GetMimeType(item.ext), true);
                                    return;
                                }
                            }
                        }
                        res.StatusCode = 404;
                        res.Close();
                        return;
                    }
                    finally { _engine.Thumbs.LeaveForeground(); }
                }

                if (method == "POST" && path == "/api/reveal")
                {
                    Dictionary<string, object> d = ReadJsonBody(req);
                    string libId = GetStr(d, "libId");
                    LibraryIndex idx = _engine.GetIndex(libId);
                    if (idx == null) { WriteJson(res, FastJson.ErrorJson("找不到索引"), 404); return; }

                    object idxObj;
                    int i;
                    if (d.TryGetValue("index", out idxObj) && idxObj != null && int.TryParse(idxObj.ToString(), out i) && i >= 0 && i < idx.items.Count)
                    {
                        string fullPath = Path.Combine(idx.summary.rootPath, idx.items[i].relPath.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(fullPath))
                        {
                            RevealInExplorerForeground(fullPath, true);
                            WriteJson(res, FastJson.OkJson());
                            return;
                        }
                    }
                    else
                    {
                        string folder = GetStr(d, "folder");
                        string fullDir = string.IsNullOrEmpty(folder)
                            ? idx.summary.rootPath
                            : Path.Combine(idx.summary.rootPath, folder.Replace('/', Path.DirectorySeparatorChar));
                        if (Directory.Exists(fullDir))
                        {
                            RevealInExplorerForeground(fullDir, false);
                            WriteJson(res, FastJson.OkJson());
                            return;
                        }
                    }
                    WriteJson(res, FastJson.ErrorJson("找不到檔案或資料夾"), 404);
                    return;
                }

                if (method == "POST" && path == "/api/open-default")
                {
                    Dictionary<string, object> d = ReadJsonBody(req);
                    string libId = GetStr(d, "libId");
                    int i = 0;
                    int.TryParse(GetStr(d, "index"), out i);
                    LibraryIndex idx = _engine.GetIndex(libId);
                    if (idx != null && i >= 0 && i < idx.items.Count)
                    {
                        string fullPath = Path.Combine(idx.summary.rootPath, idx.items[i].relPath.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(fullPath))
                        {
                            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
                            WriteJson(res, FastJson.OkJson());
                            return;
                        }
                    }
                    WriteJson(res, FastJson.ErrorJson("找不到檔案"), 404);
                    return;
                }

                /* ---------- v3.0 檔案總管操作 API ---------- */
                if (method == "POST" && path == "/api/fs/clipboard-set")
                {
                    Dictionary<string, object> d = ReadJsonBody(req);
                    string libId = GetStr(d, "libId");
                    bool cut = GetBool(d, "cut", false);
                    List<string> relPaths = GetStrList(d, "relPaths");
                    LibraryIndex idx = _engine.GetIndex(libId);
                    if (idx == null) { WriteJson(res, FastJson.ErrorJson("找不到索引"), 404); return; }

                    List<string> fulls = new List<string>();
                    foreach (string rel in relPaths)
                    {
                        string f = Path.Combine(idx.summary.rootPath, rel.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(f)) fulls.Add(f);
                    }
                    SetWindowsClipboardFiles(fulls, cut);
                    WriteJson(res, "{\"ok\":true,\"count\":" + fulls.Count + "}");
                    return;
                }

                if (method == "POST" && path == "/api/fs/paste")
                {
                    Dictionary<string, object> d = ReadJsonBody(req);
                    string targetLibId = GetStr(d, "targetLibId");
                    string targetFolder = GetStr(d, "targetFolder");
                    bool useSysClip = GetBool(d, "useSystemClipboard", false);
                    bool move = GetBool(d, "move", false);
                    List<string> srcFullPaths = new List<string>();

                    if (useSysClip)
                    {
                        bool sysCut;
                        srcFullPaths = GetWindowsClipboardFiles(out sysCut);
                        if (sysCut) move = true;
                    }
                    else
                    {
                        string srcLibId = GetStr(d, "srcLibId");
                        LibraryIndex srcIdx = _engine.GetIndex(srcLibId);
                        if (srcIdx != null)
                        {
                            foreach (string rel in GetStrList(d, "relPaths"))
                            {
                                string f = Path.Combine(srcIdx.summary.rootPath, rel.Replace('/', Path.DirectorySeparatorChar));
                                if (File.Exists(f)) srcFullPaths.Add(f);
                            }
                        }
                    }

                    if (srcFullPaths.Count == 0)
                    {
                        WriteJson(res, FastJson.ErrorJson("剪貼簿中沒有可貼上的檔案"), 400);
                        return;
                    }
                    List<string> errors;
                    int ok = _engine.PasteFiles(targetLibId, targetFolder, srcFullPaths, move, out errors);
                    StringBuilder sb = new StringBuilder();
                    sb.Append("{\"ok\":true,\"count\":").Append(ok);
                    sb.Append(",\"errors\":").Append(errors.Count);
                    sb.Append('}');
                    WriteJson(res, sb.ToString());
                    return;
                }

                if (method == "POST" && path == "/api/fs/delete")
                {
                    Dictionary<string, object> d = ReadJsonBody(req);
                    string libId = GetStr(d, "libId");
                    List<string> relPaths = GetStrList(d, "relPaths");
                    List<string> errors;
                    int deleted = _engine.DeleteFilesToRecycleBin(libId, relPaths, out errors);
                    WriteJson(res, "{\"ok\":true,\"deleted\":" + deleted + ",\"errors\":" + errors.Count + "}");
                    return;
                }

                if (method == "POST" && path == "/api/fs/rename")
                {
                    Dictionary<string, object> d = ReadJsonBody(req);
                    string libId = GetStr(d, "libId");
                    string relPath = GetStr(d, "relPath");
                    string newName = GetStr(d, "newName");
                    string err;
                    string newRel = _engine.RenameFile(libId, relPath, newName, out err);
                    if (newRel == null) { WriteJson(res, FastJson.ErrorJson(err), 400); return; }
                    StringBuilder sb = new StringBuilder();
                    sb.Append("{\"ok\":true,\"newRelPath\":");
                    FastJson.AppendEscaped(sb, newRel);
                    sb.Append('}');
                    WriteJson(res, sb.ToString());
                    return;
                }

                /* ---------- v3.0 圖片編輯存檔與快取清理 API ---------- */
                if (method == "POST" && path == "/api/image/save")
                {
                    Dictionary<string, object> d = ReadJsonBody(req);
                    string libId = GetStr(d, "libId");
                    string relPath = GetStr(d, "relPath");
                    string dataUrl = GetStr(d, "dataUrl");
                    string format = GetStr(d, "format").ToLowerInvariant();
                    string mode = GetStr(d, "mode"); // "copy" | "overwrite" | "saveAs"
                    if (string.IsNullOrEmpty(format)) format = "jpg";

                    int comma = dataUrl.IndexOf(',');
                    string b64 = comma >= 0 ? dataUrl.Substring(comma + 1) : dataUrl;
                    byte[] bytes = Convert.FromBase64String(b64);

                    LibraryIndex idx = _engine.GetIndex(libId);
                    if (idx == null) { WriteJson(res, FastJson.ErrorJson("找不到索引"), 404); return; }
                    string srcFull = Path.Combine(idx.summary.rootPath, relPath.Replace('/', Path.DirectorySeparatorChar));
                    string dir = Path.GetDirectoryName(srcFull);
                    string stem = Path.GetFileNameWithoutExtension(srcFull);
                    string dotExt = "." + (format == "jpeg" ? "jpg" : format);

                    string dstFull = null;
                    if (mode == "overwrite")
                    {
                        dstFull = Path.Combine(dir, stem + dotExt);
                    }
                    else if (mode == "saveAs")
                    {
                        dstFull = SaveFileNative(dir, stem + "_edited" + dotExt, format);
                        if (string.IsNullOrEmpty(dstFull)) { WriteJson(res, "{\"ok\":false,\"cancelled\":true}"); return; }
                    }
                    else
                    {
                        dstFull = GalleryEngine.MakeUniquePath(Path.Combine(dir, stem + "_edited" + dotExt));
                    }

                    string err;
                    string saved = _engine.SaveEditedImage(libId, dstFull, bytes, out err);
                    if (saved == null) { WriteJson(res, FastJson.ErrorJson(err), 500); return; }

                    StringBuilder sb = new StringBuilder();
                    sb.Append("{\"ok\":true,\"path\":");
                    FastJson.AppendEscaped(sb, saved);
                    sb.Append(",\"size\":").Append(bytes.Length);
                    sb.Append('}');
                    WriteJson(res, sb.ToString());
                    return;
                }

                if (method == "POST" && path == "/api/cache/clear")
                {
                    long freed = _engine.Thumbs.ClearAllThumbs();
                    WriteJson(res, "{\"ok\":true,\"freedBytes\":" + freed + "}");
                    return;
                }

                if (method == "POST" && path == "/api/shutdown")
                {
                    WriteJson(res, FastJson.OkJson());
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        Thread.Sleep(150);
                        _running = false;
                        try { _listener.Stop(); } catch { }
                        Application.Exit();
                        Environment.Exit(0);
                    });
                    return;
                }

                WriteJson(res, FastJson.ErrorJson("Not Found"), 404);
            }
            catch (Exception ex)
            {
                try { WriteJson(res, FastJson.ErrorJson(ex.Message), 500); } catch { }
            }
        }

        private static void ServeFile(HttpListenerRequest req, HttpListenerResponse res, string fullPath, string contentType, bool supportRange)
        {
            FileInfo fi = new FileInfo(fullPath);
            long totalLen = fi.Length;
            res.ContentType = contentType;
            res.Headers["Accept-Ranges"] = supportRange ? "bytes" : "none";

            string rangeHeader = supportRange ? req.Headers["Range"] : null;
            long start = 0, end = totalLen - 1;
            bool isPartial = false;

            if (!string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes="))
            {
                string[] r = rangeHeader.Substring(6).Split('-');
                if (r.Length == 2)
                {
                    if (!string.IsNullOrEmpty(r[0])) long.TryParse(r[0], out start);
                    if (!string.IsNullOrEmpty(r[1])) long.TryParse(r[1], out end);
                    if (end >= totalLen) end = totalLen - 1;
                    if (start >= 0 && start <= end) isPartial = true;
                }
            }

            long toSend = end - start + 1;
            res.StatusCode = isPartial ? 206 : 200;
            if (isPartial)
                res.Headers["Content-Range"] = "bytes " + start + "-" + end + "/" + totalLen;
            res.ContentLength64 = toSend;

            byte[] buf = new byte[65536];
            using (FileStream fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (start > 0) fs.Seek(start, SeekOrigin.Begin);
                long remaining = toSend;
                while (remaining > 0)
                {
                    int read = fs.Read(buf, 0, (int)Math.Min(buf.Length, remaining));
                    if (read <= 0) break;
                    try { res.OutputStream.Write(buf, 0, read); }
                    catch { break; }
                    remaining -= read;
                }
            }
            try { res.OutputStream.Close(); } catch { }
        }

        private static string PickFolderNative()
        {
            string result = null;
            Thread t = new Thread((ThreadStart)delegate
            {
                try
                {
                    using (Form owner = new Form { TopMost = true, ShowInTaskbar = false, WindowState = FormWindowState.Minimized })
                    {
                        owner.Show();
                        owner.Activate();
                        using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                        {
                            dlg.Description = "請選擇要掃描並建立索引的圖片大資料夾";
                            dlg.ShowNewFolderButton = false;
                            if (dlg.ShowDialog(owner) == DialogResult.OK)
                                result = dlg.SelectedPath;
                        }
                    }
                }
                catch { }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            return result;
        }

        private static string SaveFileNative(string initialDir, string defaultName, string fmt)
        {
            string result = null;
            Thread t = new Thread((ThreadStart)delegate
            {
                try
                {
                    using (Form owner = new Form { TopMost = true, ShowInTaskbar = false, WindowState = FormWindowState.Minimized })
                    {
                        owner.Show();
                        owner.Activate();
                        using (SaveFileDialog dlg = new SaveFileDialog())
                        {
                            dlg.Title = "另存編輯後的圖片";
                            dlg.InitialDirectory = Directory.Exists(initialDir) ? initialDir : "";
                            dlg.FileName = defaultName;
                            dlg.Filter = "JPEG (*.jpg)|*.jpg|WebP (*.webp)|*.webp|PNG (*.png)|*.png|BMP (*.bmp)|*.bmp|所有檔案 (*.*)|*.*";
                            if (dlg.ShowDialog(owner) == DialogResult.OK)
                                result = dlg.FileName;
                        }
                    }
                }
                catch { }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            return result;
        }

        private static void SetWindowsClipboardFiles(List<string> fullPaths, bool cut)
        {
            Thread t = new Thread((ThreadStart)delegate
            {
                try
                {
                    if (fullPaths.Count == 0) return;
                    DataObject data = new DataObject();
                    StringCollection sc = new StringCollection();
                    foreach (string p in fullPaths) sc.Add(p);
                    data.SetFileDropList(sc);
                    MemoryStream dropEffect = new MemoryStream(new byte[] { (byte)(cut ? 2 : 5), 0, 0, 0 });
                    data.SetData("Preferred DropEffect", dropEffect);
                    Clipboard.SetDataObject(data, true);
                }
                catch { }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
        }

        private static List<string> GetWindowsClipboardFiles(out bool isCut)
        {
            List<string> files = new List<string>();
            bool cutFlag = false;
            Thread t = new Thread((ThreadStart)delegate
            {
                try
                {
                    if (Clipboard.ContainsFileDropList())
                    {
                        StringCollection sc = Clipboard.GetFileDropList();
                        foreach (string s in sc) files.Add(s);
                        IDataObject dobj = Clipboard.GetDataObject();
                        if (dobj != null && dobj.GetDataPresent("Preferred DropEffect"))
                        {
                            Stream st = dobj.GetData("Preferred DropEffect") as Stream;
                            if (st != null && st.Length >= 1)
                            {
                                int b = st.ReadByte();
                                cutFlag = (b == 2);
                            }
                        }
                    }
                }
                catch { }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            isCut = cutFlag;
            return files;
        }

        private static void LaunchAppWindow(string url)
        {
            try
            {
                string[] candidates =
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
                };
                foreach (string b in candidates)
                {
                    if (File.Exists(b))
                    {
                        Process.Start(new ProcessStartInfo(b, "--app=\"" + url + "\" --window-size=1440,920") { UseShellExecute = false });
                        return;
                    }
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            }
        }

        private static int PickAvailablePort(int preferred)
        {
            try
            {
                TcpListener l = new TcpListener(IPAddress.Loopback, preferred);
                l.Start();
                l.Stop();
                return preferred;
            }
            catch
            {
                TcpListener l = new TcpListener(IPAddress.Loopback, 0);
                l.Start();
                int port = ((IPEndPoint)l.LocalEndpoint).Port;
                l.Stop();
                return port;
            }
        }

        private static byte[] LoadEmbeddedBytes(string logicalName)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(logicalName))
            {
                if (s == null) throw new InvalidOperationException("Missing resource: " + logicalName);
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        private static Icon LoadTrayIcon(byte[] iconBytes)
        {
            try
            {
                using (MemoryStream ms = new MemoryStream(iconBytes))
                    return new Icon(ms, SystemInformation.SmallIconSize);
            }
            catch
            {
                return SystemIcons.Application;
            }
        }

        private static void RevealInExplorerForeground(string fullPath, bool selectFile)
        {
            try { AllowSetForegroundWindow(-1); } catch { }
            string args = selectFile ? ("/select,\"" + fullPath + "\"") : ("\"" + fullPath + "\"");
            string targetDir = selectFile ? Path.GetFileName(Path.GetDirectoryName(fullPath)) : Path.GetFileName(fullPath.TrimEnd('\\', '/'));
            IntPtr prevFg = GetForegroundWindow();
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    IntPtr found = IntPtr.Zero;
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        Thread.Sleep(80);
                        IntPtr best = FindExplorerWindow(targetDir, prevFg);
                        if (best != IntPtr.Zero) { found = best; break; }
                    }
                    if (found != IntPtr.Zero)
                    {
                        if (IsIconic(found)) ShowWindow(found, 9); // SW_RESTORE
                        else ShowWindow(found, 5); // SW_SHOW

                        uint curThread = GetCurrentThreadId();
                        uint pid;
                        uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                        if (fgThread != curThread) AttachThreadInput(curThread, fgThread, true);
                        try
                        {
                            BringWindowToTop(found);
                            SetForegroundWindow(found);
                        }
                        finally
                        {
                            if (fgThread != curThread) AttachThreadInput(curThread, fgThread, false);
                        }
                    }
                }
                catch { }
            });
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private static IntPtr FindExplorerWindow(string titleHint, IntPtr prevFg)
        {
            IntPtr exact = IntPtr.Zero;
            IntPtr fallback = IntPtr.Zero;
            EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;
                StringBuilder cls = new StringBuilder(64);
                GetClassName(hWnd, cls, cls.Capacity);
                if (!string.Equals(cls.ToString(), "CabinetWClass", StringComparison.Ordinal)) return true;

                StringBuilder title = new StringBuilder(256);
                GetWindowText(hWnd, title, title.Capacity);
                string t = title.ToString();
                if (!string.IsNullOrEmpty(titleHint) && t.IndexOf(titleHint, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    exact = hWnd;
                    return false;
                }
                if (fallback == IntPtr.Zero && hWnd != prevFg) fallback = hWnd;
                return true;
            }, IntPtr.Zero);
            return exact != IntPtr.Zero ? exact : fallback;
        }

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int dwProcessId);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        private static string GetMimeType(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant())
            {
                case "jpg":
                case "jpeg":
                case "jfif": return "image/jpeg";
                case "png": return "image/png";
                case "gif": return "image/gif";
                case "webp": return "image/webp";
                case "bmp": return "image/bmp";
                case "svg": return "image/svg+xml";
                case "ico": return "image/x-icon";
                case "avif": return "image/avif";
                case "heic":
                case "heif": return "image/heic";
                case "tif":
                case "tiff": return "image/tiff";
                case "mp4":
                case "m4v": return "video/mp4";
                case "mov": return "video/quicktime";
                case "webm": return "video/webm";
                case "mkv": return "video/x-matroska";
                case "avi": return "video/x-msvideo";
                default: return "application/octet-stream";
            }
        }
    }
}
