using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FolderGallery
{
    public sealed class ThumbnailService : IDisposable
    {
        private readonly string _thumbsRoot;
        private readonly SemaphoreSlim _fgGate;
        private readonly SemaphoreSlim _bgGate;
        private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _inflight = new ConcurrentDictionary<string, Lazy<Task<string>>>();
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _libCacheIndex = new ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte> _preparedLibDirs = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private readonly BlockingCollection<Action> _staQueue = new BlockingCollection<Action>();
        private readonly Thread[] _staThreads;
        private int _fgActive;

        [ThreadStatic]
        private static SHA1 _tlsSha1;

        private static readonly HashSet<string> WicImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".jfif", ".webp"
        };

        private static readonly HashSet<string> JpegExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".jfif"
        };

        public int MaxBgWorkers { get; private set; }
        public bool HasForegroundActivity { get { return Volatile.Read(ref _fgActive) > 0; } }

        public ThumbnailService(string dataRoot)
        {
            _thumbsRoot = Path.Combine(dataRoot, "thumbs");
            Directory.CreateDirectory(_thumbsRoot);

            int fgWorkers = Math.Max(4, Math.Min(10, Environment.ProcessorCount));
            _fgGate = new SemaphoreSlim(fgWorkers, fgWorkers);

            // 滿速背景工作池（實測 24 核可達 450+ img/s），前景互動時會自動禮讓
            MaxBgWorkers = Math.Max(8, Math.Min(20, Environment.ProcessorCount));
            _bgGate = new SemaphoreSlim(MaxBgWorkers, MaxBgWorkers);

            // 6 條 STA 執行緒處理影片 / HEIC / Shell 快取
            _staThreads = new Thread[6];
            for (int i = 0; i < _staThreads.Length; i++)
            {
                Thread t = new Thread(StaWorkerLoop);
                t.IsBackground = true;
                t.Priority = ThreadPriority.BelowNormal;
                t.Name = "ShellThumbSTA-" + i;
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                _staThreads[i] = t;
            }
        }

        public void EnterForeground() { Interlocked.Increment(ref _fgActive); }
        public void LeaveForeground() { Interlocked.Decrement(ref _fgActive); }

        private void StaWorkerLoop()
        {
            foreach (Action work in _staQueue.GetConsumingEnumerable())
            {
                try { work(); } catch { }
            }
        }

        public static string ComputeHash(string relPath, long size, long mtimeMs)
        {
            SHA1 sha = _tlsSha1;
            if (sha == null) { sha = SHA1.Create(); _tlsSha1 = sha; }
            string key = relPath + "|" + size + "|" + mtimeMs;
            byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
            char[] c = new char[bytes.Length * 2];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < bytes.Length; i++)
            {
                int b = bytes[i];
                c[i * 2] = hex[b >> 4];
                c[i * 2 + 1] = hex[b & 0xF];
            }
            return new string(c);
        }

        public string GetCachePathFromHash(string libId, string hash)
        {
            return Path.Combine(_thumbsRoot, libId, hash.Substring(0, 2), hash + ".jpg");
        }

        public string GetCachePath(string libId, string relPath, long size, long mtimeMs)
        {
            return GetCachePathFromHash(libId, ComputeHash(relPath, size, mtimeMs));
        }

        private ConcurrentDictionary<string, byte> EnsureLibIndexLoaded(string libId)
        {
            return _libCacheIndex.GetOrAdd(libId, id =>
            {
                ConcurrentDictionary<string, byte> set = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
                string libDir = Path.Combine(_thumbsRoot, id);
                if (Directory.Exists(libDir))
                {
                    try
                    {
                        foreach (string f in Directory.EnumerateFiles(libDir, "*.jpg", SearchOption.AllDirectories))
                        {
                            string name = Path.GetFileNameWithoutExtension(f);
                            if (name.Length == 40) set.TryAdd(name, 1);
                        }
                    }
                    catch { }
                }
                return set;
            });
        }

        public void EnsureLibSubdirs(string libId)
        {
            if (_preparedLibDirs.ContainsKey(libId)) return;
            string libDir = Path.Combine(_thumbsRoot, libId);
            Directory.CreateDirectory(libDir);
            const string hex = "0123456789abcdef";
            for (int i = 0; i < 16; i++)
            {
                for (int j = 0; j < 16; j++)
                {
                    Directory.CreateDirectory(Path.Combine(libDir, "" + hex[i] + hex[j]));
                }
            }
            _preparedLibDirs.TryAdd(libId, 1);
        }

        public bool IsCached(string libId, string relPath, long size, long mtimeMs)
        {
            string hash = ComputeHash(relPath, size, mtimeMs);
            return EnsureLibIndexLoaded(libId).ContainsKey(hash);
        }

        public bool TryGetCachedPathFast(string libId, string relPath, long size, long mtimeMs, out string cachePath)
        {
            string hash = ComputeHash(relPath, size, mtimeMs);
            cachePath = GetCachePathFromHash(libId, hash);
            if (EnsureLibIndexLoaded(libId).ContainsKey(hash))
            {
                if (File.Exists(cachePath)) return true;
                byte rm;
                EnsureLibIndexLoaded(libId).TryRemove(hash, out rm);
            }
            return false;
        }

        public bool GenerateSyncFast(string libId, string fullPath, string relPath, long size, long mtimeMs, bool isBackground)
        {
            string hash = ComputeHash(relPath, size, mtimeMs);
            ConcurrentDictionary<string, byte> idxSet = EnsureLibIndexLoaded(libId);
            if (idxSet.ContainsKey(hash)) return false;
            if (!File.Exists(fullPath)) return false;

            EnsureLibSubdirs(libId);
            string cachePath = GetCachePathFromHash(libId, hash);
            if (File.Exists(cachePath)) { idxSet.TryAdd(hash, 1); return false; }

            string ext = Path.GetExtension(fullPath);
            bool ok = false;
            if (WicImageExts.Contains(ext))
            {
                ok = TryGenerateWithWicFast(fullPath, cachePath, 260, JpegExts.Contains(ext));
            }
            if (!ok)
            {
                ok = RunOnStaAsync(() => TryGenerateWithShell(fullPath, cachePath, 260)).GetAwaiter().GetResult();
            }
            if (ok)
            {
                idxSet.TryAdd(hash, 1);
                return true;
            }
            return false;
        }

        public Task<string> GetOrCreateAsync(string libId, string fullPath, string relPath, long size, long mtimeMs, bool isBackground = false)
        {
            string cachePath;
            if (TryGetCachedPathFast(libId, relPath, size, mtimeMs, out cachePath))
                return Task.FromResult(cachePath);

            string hash = ComputeHash(relPath, size, mtimeMs);
            Lazy<Task<string>> lazy = _inflight.GetOrAdd(cachePath,
                cp => new Lazy<Task<string>>(() => GenerateInternalAsync(libId, hash, fullPath, cp, isBackground), LazyThreadSafetyMode.ExecutionAndPublication));

            return AwaitAndCleanupAsync(cachePath, lazy.Value);
        }

        private async Task<string> AwaitAndCleanupAsync(string cachePath, Task<string> task)
        {
            try
            {
                return await task.ConfigureAwait(false);
            }
            finally
            {
                Lazy<Task<string>> removed;
                _inflight.TryRemove(cachePath, out removed);
            }
        }

        private async Task<string> GenerateInternalAsync(string libId, string hash, string fullPath, string cachePath, bool isBackground)
        {
            if (File.Exists(cachePath))
            {
                EnsureLibIndexLoaded(libId).TryAdd(hash, 1);
                return cachePath;
            }
            if (!File.Exists(fullPath)) return null;

            SemaphoreSlim gate = isBackground ? _bgGate : _fgGate;
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (File.Exists(cachePath))
                {
                    EnsureLibIndexLoaded(libId).TryAdd(hash, 1);
                    return cachePath;
                }
                EnsureLibSubdirs(libId);

                string ext = Path.GetExtension(fullPath);
                bool ok = false;
                if (WicImageExts.Contains(ext))
                {
                    ok = await Task.Run(() => TryGenerateWithWicFast(fullPath, cachePath, 260, JpegExts.Contains(ext))).ConfigureAwait(false);
                }
                if (!ok)
                {
                    ok = await RunOnStaAsync(() => TryGenerateWithShell(fullPath, cachePath, 260)).ConfigureAwait(false);
                }
                if (ok && File.Exists(cachePath))
                {
                    EnsureLibIndexLoaded(libId).TryAdd(hash, 1);
                    return cachePath;
                }
                return null;
            }
            catch
            {
                return null;
            }
            finally
            {
                gate.Release();
            }
        }

        private static ushort ReadJpegOrientationFast(Stream fs)
        {
            byte[] buf = new byte[65536];
            int len = fs.Read(buf, 0, buf.Length);
            if (len < 12 || buf[0] != 0xFF || buf[1] != 0xD8) return 1;
            int pos = 2;
            while (pos + 4 < len)
            {
                if (buf[pos] != 0xFF) break;
                byte marker = buf[pos + 1];
                if (marker == 0xDA || marker == 0xD9) break;
                int segLen = (buf[pos + 2] << 8) | buf[pos + 3];
                if (segLen < 2) break;
                if (marker == 0xE1 && pos + 10 < len && buf[pos + 4] == 'E' && buf[pos + 5] == 'x' && buf[pos + 6] == 'i' && buf[pos + 7] == 'f')
                {
                    int tiff = pos + 10;
                    if (tiff + 8 > len) return 1;
                    bool le = (buf[tiff] == 'I' && buf[tiff + 1] == 'I');
                    int ifdOffset = le
                        ? (buf[tiff + 4] | (buf[tiff + 5] << 8) | (buf[tiff + 6] << 16) | (buf[tiff + 7] << 24))
                        : ((buf[tiff + 4] << 24) | (buf[tiff + 5] << 16) | (buf[tiff + 6] << 8) | buf[tiff + 7]);
                    int ifd = tiff + ifdOffset;
                    if (ifd < tiff || ifd + 2 > len) return 1;
                    int entries = le ? (buf[ifd] | (buf[ifd + 1] << 8)) : ((buf[ifd] << 8) | buf[ifd + 1]);
                    for (int i = 0; i < entries; i++)
                    {
                        int e = ifd + 2 + i * 12;
                        if (e + 12 > len) break;
                        ushort tag = le ? (ushort)(buf[e] | (buf[e + 1] << 8)) : (ushort)((buf[e] << 8) | buf[e + 1]);
                        if (tag == 0x0112)
                        {
                            return le ? (ushort)(buf[e + 8] | (buf[e + 9] << 8)) : (ushort)((buf[e + 8] << 8) | buf[e + 9]);
                        }
                    }
                    return 1;
                }
                pos += 2 + segLen;
            }
            return 1;
        }

        private static bool TryGenerateWithWicFast(string srcPath, string dstPath, int maxDim, bool isJpeg)
        {
            try
            {
                ushort orientation = 1;
                BitmapSource src;
                using (FileStream fs = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536))
                {
                    if (isJpeg)
                    {
                        orientation = ReadJpegOrientationFast(fs);
                        fs.Position = 0;
                    }
                    BitmapImage bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bi.DecodePixelWidth = maxDim;
                    bi.StreamSource = fs;
                    bi.EndInit();
                    bi.Freeze();
                    src = bi;
                }

                if (orientation > 1 && orientation <= 8)
                    src = ApplyExifOrientation(src, orientation);

                SaveJpegDirect(src, dstPath, 78);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static BitmapSource ApplyExifOrientation(BitmapSource src, ushort orientation)
        {
            Transform tf = null;
            switch (orientation)
            {
                case 2: tf = new ScaleTransform(-1, 1); break;
                case 3: tf = new RotateTransform(180); break;
                case 4: tf = new ScaleTransform(1, -1); break;
                case 5: tf = CreateGroup(new RotateTransform(90), new ScaleTransform(-1, 1)); break;
                case 6: tf = new RotateTransform(90); break;
                case 7: tf = CreateGroup(new RotateTransform(270), new ScaleTransform(-1, 1)); break;
                case 8: tf = new RotateTransform(270); break;
            }
            if (tf == null) return src;
            TransformedBitmap tb = new TransformedBitmap(src, tf);
            tb.Freeze();
            return tb;
        }

        private static TransformGroup CreateGroup(Transform t1, Transform t2)
        {
            TransformGroup g = new TransformGroup();
            g.Children.Add(t1);
            g.Children.Add(t2);
            return g;
        }

        private static void SaveJpegDirect(BitmapSource src, string dstPath, int quality)
        {
            using (MemoryStream ms = new MemoryStream(16384))
            {
                JpegBitmapEncoder enc = new JpegBitmapEncoder();
                enc.QualityLevel = quality;
                enc.Frames.Add(BitmapFrame.Create(src));
                enc.Save(ms);
                using (FileStream outFs = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    ms.WriteTo(outFs);
                }
            }
        }

        private Task<bool> RunOnStaAsync(Func<bool> action)
        {
            TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>();
            _staQueue.Add(delegate
            {
                try { tcs.TrySetResult(action()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
            return tcs.Task;
        }

        private static bool TryGenerateWithShell(string srcPath, string dstPath, int size)
        {
            IntPtr hBitmap = IntPtr.Zero;
            IShellItemImageFactory factory = null;
            try
            {
                Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                int hr = SHCreateItemFromParsingName(srcPath, IntPtr.Zero, ref iid, out factory);
                if (hr != 0 || factory == null) return false;

                SIZE sz = new SIZE();
                sz.cx = size;
                sz.cy = size;
                // 先試 Windows 既有縮圖快取（極快），無快取再要求產生縮圖
                hr = factory.GetImage(sz, SIIGBF.SIIGBF_BIGGERSIZEOK | SIIGBF.SIIGBF_INCACHEONLY, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero)
                    hr = factory.GetImage(sz, SIIGBF.SIIGBF_BIGGERSIZEOK | SIIGBF.SIIGBF_THUMBNAILONLY, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero)
                    hr = factory.GetImage(sz, SIIGBF.SIIGBF_BIGGERSIZEOK, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero) return false;

                BitmapSource bmp = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                SaveJpegDirect(bmp, dstPath, 78);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }

        public void DeleteLibraryThumbs(string libId)
        {
            ConcurrentDictionary<string, byte> removedSet;
            _libCacheIndex.TryRemove(libId, out removedSet);
            byte rmDir;
            _preparedLibDirs.TryRemove(libId, out rmDir);
            string dir = Path.Combine(_thumbsRoot, libId);
            if (Directory.Exists(dir))
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        public long ClearAllThumbs()
        {
            _libCacheIndex.Clear();
            _preparedLibDirs.Clear();
            long freed = 0;
            try
            {
                if (Directory.Exists(_thumbsRoot))
                {
                    foreach (string f in Directory.EnumerateFiles(_thumbsRoot, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            FileInfo fi = new FileInfo(f);
                            freed += fi.Length;
                            fi.Delete();
                        }
                        catch { }
                    }
                    foreach (string d in Directory.GetDirectories(_thumbsRoot))
                    {
                        try { Directory.Delete(d, true); } catch { }
                    }
                }
            }
            catch { }
            return freed;
        }

        public void Dispose()
        {
            _staQueue.CompleteAdding();
            _fgGate.Dispose();
            _bgGate.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx; public int cy; }

        [Flags]
        private enum SIIGBF
        {
            SIIGBF_RESIZETOFIT = 0x00,
            SIIGBF_BIGGERSIZEOK = 0x01,
            SIIGBF_MEMORYONLY = 0x02,
            SIIGBF_ICONONLY = 0x04,
            SIIGBF_THUMBNAILONLY = 0x08,
            SIIGBF_INCACHEONLY = 0x10
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage([In] SIZE size, [In] SIIGBF flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
